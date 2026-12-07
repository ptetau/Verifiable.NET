#!/usr/bin/env python3
"""Measure how the verifier's cost grows with the size of the program it checks (S4, #288).

The static complexity tool can tell the Big-O of very few analyzer methods (they walk Roslyn trees, which have no
simple input size). This measures the whole pipeline instead: for each shape below it generates programs of size
n, 2n and 4n, checks them with verifiable-query, and fits the growth exponent k (cost ~ size^k) of

  queries    number of solver queries (deterministic)
  rlimit     total Z3 work units over all obligations (deterministic for a pinned Z3)
  elapsedMs  wall time (noisy; reported, never gated)

A shape fails when an exponent of a deterministic counter exceeds its limit in scaling-baseline.json.

Usage:
  scaling.py run <query.dll> <out.json> [--shapes a,b] [--canary]
  scaling.py compare <baseline.json> <out.json>      prints Markdown, exit 1 on a regression
  scaling.py baseline <out.json> <baseline.json>     writes limits = measured exponent + margin
"""
import json
import math
import os
import subprocess
import sys
import tempfile

SIZES = (8, 16, 32)
MARGIN = 0.35  # a linear counter may read 1.0 to 1.2; quadratic reads about 2


def header():
    return "using Verifiable.Contracts;\n[assembly: Verifiable]\n"


def methods(n):
    """n independent small methods: cost should grow linearly."""
    body = "".join(
        f"    public static int F{i}(int x)\n    {{\n        Spec.Requires(x >= 0 && x < 1000, \"small\");\n"
        f"        Spec.Ensures<int>(r => r > x, \"grows\");\n        return x + {i + 1};\n    }}\n\n" for i in range(n))
    return header() + "public static class G\n{\n" + body + "}\n"


def straight(n):
    """One method with n assignments in a row: SSA and the formula grow with n."""
    steps = "".join("        y = y + 1;\n" for _ in range(n))
    return header() + (
        "public static class G\n{\n    public static int F(int x)\n    {\n"
        "        Spec.Requires(x >= 0 && x < 1000, \"small\");\n"
        f"        Spec.Ensures<int>(r => r == x + {n}, \"adds n\");\n"
        f"        var y = x;\n{steps}        return y;\n    }}\n}}\n")


def branches(n):
    """One method with n branches in a row: paths double each time, the encoding must not."""
    steps = "".join(f"        if (x > {i}) {{ y = y + 1; }}\n" for i in range(n))
    return header() + (
        "public static class G\n{\n    public static int F(int x)\n    {\n"
        "        Spec.Requires(x >= 0 && x < 1000, \"small\");\n"
        f"        Spec.Ensures<int>(r => r >= x && r <= x + {n}, \"bounded\");\n"
        f"        var y = x;\n{steps}        return y;\n    }}\n}}\n")


def calls(n):
    """A chain of n methods, each calling the previous one: modular checking should stay linear."""
    parts = ["    public static int F0(int x)\n    {\n        Spec.Requires(x >= 0 && x < 1000, \"small\");\n"
             "        Spec.Ensures<int>(r => r == x, \"same\");\n        return x;\n    }\n\n"]
    for i in range(1, n):
        parts.append(f"    public static int F{i}(int x)\n    {{\n        Spec.Requires(x >= 0 && x < 1000, \"small\");\n"
                     f"        Spec.Ensures<int>(r => r == x, \"same\");\n        return F{i - 1}(x);\n    }}\n\n")
    return header() + "public static class G\n{\n" + "".join(parts) + "}\n"


def canary(n):
    """Self-test: a generator whose program grows with n squared, so its counters must read about 2 and fail."""
    return methods(n * n // 4)


SHAPES = {"methods": methods, "straight": straight, "branches": branches, "calls": calls}


def measure(dll, source):
    with tempfile.TemporaryDirectory() as d:
        path = os.path.join(d, "Scale.cs")
        with open(path, "w", encoding="utf-8") as f:
            f.write(source)
        env = dict(os.environ, VERIFIABLE_CACHE_DIR=os.path.join(d, "cache"))  # an empty cache: every query runs
        r = subprocess.run(["dotnet", dll, "check", "--file", path, "--stats", "--profile", "--format", "json",
                            "--limit", "1000"], capture_output=True, text=True, env=env)
        if r.returncode not in (0, 1, 2):
            raise SystemExit(f"[scaling] verifiable-query failed (exit {r.returncode}): {r.stderr[-400:]}")
        data = json.loads(r.stdout)
        profile = data.get("profile") or []
        return {
            "status": data["status"],
            "queries": data["stats"]["queries"],
            "rlimit": sum(p.get("rlimitCount") or 0 for p in profile),
            "elapsedMs": data["stats"]["elapsedMs"],
        }


def exponent(points, key):
    """Least-squares slope of log(cost) over log(size)."""
    xs = [math.log(n) for n, m in points if m[key] > 0]
    ys = [math.log(m[key]) for n, m in points if m[key] > 0]
    if len(xs) < 2:
        return 0.0
    mx, my = sum(xs) / len(xs), sum(ys) / len(ys)
    return round(sum((x - mx) * (y - my) for x, y in zip(xs, ys)) / sum((x - mx) ** 2 for x in xs), 2)


def run(dll, out, shapes, use_canary):
    gens = {"canary": canary} if use_canary else {k: SHAPES[k] for k in shapes}
    result = {}
    for name, gen in gens.items():
        points = [(n, measure(dll, gen(n))) for n in SIZES]
        bad = [m["status"] for _, m in points if m["status"] != "proved"]
        result[name] = {
            "sizes": [{"n": n, **m} for n, m in points],
            "exponents": {k: exponent(points, k) for k in ("queries", "rlimit", "elapsedMs")},
            "allProved": not bad,
        }
        print(f"[scaling] {name}: {result[name]['exponents']}", file=sys.stderr)
    with open(out, "w", encoding="utf-8") as f:
        json.dump(result, f, indent=1, sort_keys=True)
        f.write("\n")


def compare(baseline_path, out_path):
    base = json.load(open(baseline_path, encoding="utf-8"))
    cur = json.load(open(out_path, encoding="utf-8"))
    failed = False
    print("### Scaling (advisory)\n")
    print("Growth exponent k (cost ~ size^k) over sizes " + ", ".join(map(str, SIZES)) + ". Time is shown, not gated.\n")
    print("| Shape | queries k (limit) | rlimit k (limit) | time k | All proved |\n| --- | --- | --- | --- | --- |")
    for name, r in sorted(cur.items()):
        limits = base.get(name, base.get("methods"))
        e = r["exponents"]
        cells = []
        for k in ("queries", "rlimit"):
            over = e[k] > limits[k]
            failed |= over
            cells.append(f"{'**' if over else ''}{e[k]}{'**' if over else ''} ({limits[k]})")
        failed |= not r["allProved"]
        print(f"| {name} | {cells[0]} | {cells[1]} | {e['elapsedMs']} | {'yes' if r['allProved'] else '**no**'} |")
    return 1 if failed else 0


def make_baseline(out_path, baseline_path):
    cur = json.load(open(out_path, encoding="utf-8"))
    base = {name: {k: round(max(1.0, r["exponents"][k]) + MARGIN, 2) for k in ("queries", "rlimit")}
            for name, r in sorted(cur.items())}
    with open(baseline_path, "w", encoding="utf-8") as f:
        json.dump(base, f, indent=2, sort_keys=True)
        f.write("\n")


def main(argv):
    if len(argv) < 2:
        print(__doc__, file=sys.stderr)
        return 3
    if argv[1] == "run":
        shapes = sorted(SHAPES)
        if "--shapes" in argv:
            shapes = argv[argv.index("--shapes") + 1].split(",")
        run(argv[2], argv[3], shapes, "--canary" in argv)
        return 0
    if argv[1] == "compare":
        return compare(argv[2], argv[3])
    if argv[1] == "baseline":
        make_baseline(argv[2], argv[3])
        return 0
    print(__doc__, file=sys.stderr)
    return 3


if __name__ == "__main__":
    sys.exit(main(sys.argv))
