"""Counts analyzer findings per rule ID from the SARIF logs that a build with -p:QualitySarif=true writes.

A finding is (rule, file, line, column). The same finding reported by several target frameworks of one project is counted
once. Verifiable rules (VER*) and compiler diagnostics (CS*) are not counted: the build itself enforces them.
Usage: python3 sarif_counts.py <sarif dir> <repo root> [--findings <out.json>]
Prints {"rules": {"<id>": <count>, ...}} sorted by rule ID, so the output is byte-identical for the same input.
"""
import json, os, sys
from urllib.parse import unquote, urlparse

COUNTED_PREFIXES = ("CA", "IDE", "S", "MA", "BIG")  # BIG = ComplexityAnalysis.Analyzers
NOT_COUNTED = ("VER", "CS", "NU", "RS", "SYSLIB", "NETSDK", "AD", "BIG9000")


def counted(rule):
    return rule.startswith(COUNTED_PREFIXES) and not rule.startswith(NOT_COUNTED)


def main(argv):
    sarif_dir, root = argv[1], os.path.realpath(argv[2])
    out = argv[argv.index("--findings") + 1] if "--findings" in argv else None
    seen = set()
    for name in sorted(os.listdir(sarif_dir)):
        if not name.endswith(".sarif"):
            continue
        with open(os.path.join(sarif_dir, name), encoding="utf-8-sig") as f:
            log = json.load(f)
        for run in log.get("runs", []):
            for res in run.get("results", []):
                rule = res.get("ruleId", "")
                if not counted(rule) or res.get("suppressions"):
                    continue
                loc = (res.get("locations") or [{}])[0].get("physicalLocation", {})
                uri = loc.get("artifactLocation", {}).get("uri", "")
                path = unquote(urlparse(uri).path) if uri.startswith("file:") else uri
                path = os.path.relpath(os.path.realpath(path), root) if path else "?"
                if path.startswith("..") or "/obj/" in path or path.startswith("external/"):
                    continue  # generated code and the submodule are out of scope
                region = loc.get("region", {})
                seen.add((rule, path, region.get("startLine", 0), region.get("startColumn", 0),
                          res.get("message", {}).get("text", "")))
    counts = {}
    for rule, *_ in seen:
        counts[rule] = counts.get(rule, 0) + 1
    print(json.dumps({"rules": dict(sorted(counts.items()))}, indent=2))
    if out:
        rows = sorted(seen)
        with open(out, "w", encoding="utf-8") as f:
            json.dump([{"rule": r, "file": p, "line": l, "column": c, "message": m} for r, p, l, c, m in rows], f, indent=1)


if __name__ == "__main__":
    main(sys.argv)
