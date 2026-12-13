#!/usr/bin/env python3
"""The readiness gate: is Verifiable.NET ready, by the bar in docs/readiness.md?

Usage:
  readiness.py check <repo-root> <targets.json> <reports-dir> [--only <id>]...
      Prints a Markdown table, writes <reports-dir>/result.json. Exit 0 every criterion passed, 1 any failed or was not
      measured, 3 bad input.
  readiness.py build-cost <repo-root> <reports-dir> [--runs <n>]
      Times clean builds of Verifiable.Samples.slnf with the analyzers off and on; writes build-cost.json.

Each criterion is read from facts in the repository or from a report in <reports-dir>. A criterion with no report is
"not measured", and that fails the gate: ready is a fact that the gate shows, not a claim. The report formats are in
docs/readiness.md.
"""
import json
import pathlib
import re
import statistics
import subprocess
import sys
import time
import xml.etree.ElementTree as ET

PASS, FAIL, NOT_MEASURED = "pass", "fail", "not measured"
CORPUS = "tests/Verifiable.Analyzers.Tests/Soundness/Corpus"


class BadInput(Exception):
    pass


def read_json(path):
    try:
        return json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError) as e:
        raise BadInput(f"cannot read {path}: {e}") from e


def missing(report):
    return NOT_MEASURED, "-", f"no report {report.name} (see docs/readiness.md)"


# ---- One function per criterion. Each returns (status, measured value, detail). ----------------------------------------

def corpus_run(t, root, reports):
    trx = reports / "corpus.trx"
    if not trx.exists():
        return missing(trx)
    try:
        counters = next(e for e in ET.parse(trx).iter() if e.tag.endswith("Counters"))
    except (ET.ParseError, StopIteration) as e:
        raise BadInput(f"{trx} has no test counters") from e
    total, failed = int(counters.get("total", 0)), int(counters.get("failed", 0)) + int(counters.get("error", 0))
    if total == 0:
        return FAIL, "0 tests", "the corpus run found no tests"
    ok = failed <= t["max_failed"]
    return (PASS if ok else FAIL), f"{failed} of {total} failed", "SoundnessCorpusTests, witnesses and cross-check"


def corpus_size(t, root, reports):
    counts = {"rejected": 0, "proved": 0, "known": 0}
    for f in sorted((root / CORPUS).rglob("*.cs")):
        text = f.read_text(encoding="utf-8", errors="replace")
        m = re.search(r"^//\s*@expect:\s*(rejected|proved)\s*$", text, re.M)
        if m:
            counts[m.group(1)] += 1
        if re.search(r"^//\s*@known-bug:", text, re.M):
            counts["known"] += 1
    ok = (counts["rejected"] >= t["min_rejected"] and counts["proved"] >= t["min_proved"]
          and counts["known"] <= t["max_known_bugs"])
    value = f"{counts['rejected']} rejected, {counts['proved']} proved, {counts['known']} known bugs"
    return (PASS if ok else FAIL), value, f"floor {t['min_rejected']} rejected, {t['min_proved']} proved"


def mutation_core(t, root, reports):
    md = reports / "mutation-core.md"
    if not md.exists():
        return missing(md)
    m = re.search(r"Combined score \*\*([0-9.]+)%\*\*", md.read_text(encoding="utf-8"))
    if not m:
        raise BadInput(f"{md} has no combined score")
    score = float(m.group(1))
    return (PASS if score >= t["min_score"] else FAIL), f"{score:.1f}%", "mutation.sh --full on src/Verifiable.Core"


def mutation_translator(t, root, reports):
    path = reports / "mutation-translator.json"
    if not path.exists():
        return missing(path)
    score = float(read_json(path)["score"])
    return (PASS if score >= t["min_score"] else FAIL), f"{score:.1f}%", "C# to SMT translation in src/Verifiable.Analyzers"


def refusals(t, root, reports):
    path = reports / "refusals.json"
    if not path.exists():
        return missing(path)
    projects = read_json(path)["projects"]
    methods = sum(p["methods"] for p in projects)
    accepted = sum(p["accepted"] for p in projects)
    share = accepted / methods if methods else 0.0
    ok = len(projects) >= t["min_projects"] and share >= t["min_accepted_share"]
    return (PASS if ok else FAIL), f"{share:.0%} of {methods} methods, {len(projects)} projects", \
        "accepted after the bundled code fixes"


def build_cost(t, root, reports):
    path = reports / "build-cost.json"
    if not path.exists():
        return missing(path)
    ratio = float(read_json(path)["ratio"])
    return (PASS if ratio <= t["max_ratio"] else FAIL), f"{ratio:.2f}x", "median clean build, samples, analyzers on vs off"


def agent_bench(t, root, reports):
    path = reports / "agent-bench.json"
    if not path.exists():
        return missing(path)
    r = read_json(path)
    tasks, passed = int(r["tasks"]), int(r["passed"])
    share = passed / tasks if tasks else 0.0
    ok = tasks >= t["min_tasks"] and int(r["max_tries"]) <= t["max_tries"] and share >= t["min_pass_share"]
    return (PASS if ok else FAIL), f"{passed} of {tasks} ({share:.0%})", f"proved within {r['max_tries']} tries"


def debt(t, root, reports):
    rules = read_json(root / "build/quality/baseline.json")["rules"]
    total = sum(rules.values())
    left = sum(1 for v in rules.values() if v)
    return (PASS if total <= t["max_findings"] else FAIL), f"{total:,} findings in {left} rules", "build/quality/baseline.json"


def release(t, root, reports):
    props = (root / "Directory.Build.props").read_text(encoding="utf-8")
    m = re.search(r"<VersionPrefix>(\d+)\.(\d+)\.(\d+)</VersionPrefix>", props)
    if not m:
        raise BadInput("Directory.Build.props has no VersionPrefix")
    major = int(m.group(1))
    linked = t["readme_link"] in (root / "README.md").read_text(encoding="utf-8")
    ok = major <= t["max_major"] and linked
    detail = "README links the readiness page" if linked else f"README does not link {t['readme_link']}"
    return (PASS if ok else FAIL), ".".join(m.groups()), detail


def evidence(t, root, reports):
    code_file = reports / "attest.exit"
    if not code_file.exists():
        return missing(code_file)
    code = int(code_file.read_text().strip() or "-1")
    return (PASS if code == t["attest_exit"] else FAIL), f"exit {code}", "verifiable-query attest on the samples"


CRITERIA = [
    ("corpus-run", "Soundness", "The break-it corpus passes", corpus_run),
    ("corpus-size", "Soundness", "The corpus does not shrink, no known bugs", corpus_size),
    ("mutation-core", "Soundness", "Every Core mutant is killed", mutation_core),
    ("mutation-translator", "Soundness", "Translator mutants are killed", mutation_translator),
    ("refusals", "Refusals", "Outside code is accepted after the code fixes", refusals),
    ("build-cost", "Build cost", "A verified build is at most 1.5 times slower", build_cost),
    ("agent-bench", "Usability", "Agents prove the benchmark tasks", agent_bench),
    ("debt", "Code debt", "No analyzer findings in the baseline", debt),
    ("release", "Release", "Version is 0.x and the preview promise is written", release),
    ("evidence", "Audience", "A release attestation is clean", evidence),
]


def check(root, targets_path, reports, only):
    targets = read_json(targets_path)["criteria"]
    known = {c[0] for c in CRITERIA}
    unknown = sorted(set(only) - known)
    if unknown:
        raise BadInput(f"unknown criterion: {', '.join(unknown)}")
    rows = []
    for cid, area, claim, fn in CRITERIA:
        if only and cid not in only:
            continue
        if cid not in targets:
            raise BadInput(f"{targets_path} has no target for {cid}")
        try:
            status, value, detail = fn(targets[cid], root, reports)
        except (KeyError, TypeError, ValueError) as e:
            raise BadInput(f"{cid}: a report or target lacks a field or has a wrong value ({e!r})") from e
        rows.append({"id": cid, "area": area, "claim": claim, "status": status, "value": value, "detail": detail})
    ready = all(r["status"] == PASS for r in rows)
    reports.mkdir(parents=True, exist_ok=True)
    (reports / "result.json").write_text(json.dumps({"ready": ready, "criteria": rows}, indent=2) + "\n", encoding="utf-8")
    counts = {s: sum(r["status"] == s for r in rows) for s in (PASS, FAIL, NOT_MEASURED)}
    print("### Readiness\n")
    print(f"**{'Ready' if ready else 'Not ready'}**: {counts[PASS]} passed, {counts[FAIL]} failed, "
          f"{counts[NOT_MEASURED]} not measured, of {len(rows)}. The bar is in docs/readiness.md.\n")
    print("| Criterion | Area | Status | Measured | Note |\n| --- | --- | --- | --- | --- |")
    for r in rows:
        print(f"| `{r['id']}` {r['claim']} | {r['area']} | {r['status']} | {r['value']} | {r['detail']} |")
    return 0 if ready else 1


def measure_build_cost(root, reports, runs):
    slnf = str(root / "Verifiable.Samples.slnf")
    base = ["dotnet", "build", slnf, "-c", "Release", "--no-incremental", "--no-restore", "-nologo", "-v", "q"]
    subprocess.run(["dotnet", "restore", slnf, "-nologo", "-v", "q"], check=True)
    subprocess.run(base, check=True)  # warm the build server and the proof-free parts of the toolchain

    def timed(extra):
        start = time.monotonic()
        subprocess.run(base + extra, check=True, stdout=subprocess.DEVNULL)
        return round(time.monotonic() - start, 2)

    # The proof cache would make every verified build after the first one free; give it a fresh folder each time.
    plain, verified = [], []
    for i in range(runs):
        plain.append(timed(["-p:RunAnalyzers=false"]))
        cache = reports / f"build-cost-cache-{i}"
        verified.append(timed([f"-p:VerifiableCacheDir={cache}"]))
    ratio = round(statistics.median(verified) / statistics.median(plain), 3)
    reports.mkdir(parents=True, exist_ok=True)
    out = {"plain_s": plain, "verified_s": verified, "ratio": ratio}
    (reports / "build-cost.json").write_text(json.dumps(out, indent=2) + "\n", encoding="utf-8")
    print(f"build cost: plain {plain} s, verified {verified} s, ratio {ratio}")
    return 0


def main(argv):
    if len(argv) < 2 or argv[1] not in ("check", "build-cost"):
        print(__doc__, file=sys.stderr)
        return 3
    try:
        if argv[1] == "check":
            if len(argv) < 5:
                raise BadInput("check needs <repo-root> <targets.json> <reports-dir>")
            rest, only = argv[5:], []
            while rest:
                if rest[0] != "--only" or len(rest) < 2:
                    raise BadInput(f"unexpected argument: {rest[0]}")
                only.append(rest[1])
                rest = rest[2:]
            return check(pathlib.Path(argv[2]), pathlib.Path(argv[3]), pathlib.Path(argv[4]), only)
        if len(argv) < 4:
            raise BadInput("build-cost needs <repo-root> <reports-dir>")
        runs = int(argv[5]) if len(argv) > 5 and argv[4] == "--runs" else 3
        return measure_build_cost(pathlib.Path(argv[2]), pathlib.Path(argv[3]), runs)
    except BadInput as e:
        print(f"[readiness] bad input: {e}", file=sys.stderr)
        return 3


if __name__ == "__main__":
    sys.exit(main(sys.argv))
