#!/usr/bin/env python3
"""Re-prove the kernel with each mutant that no test caught (S2, #286).

Stryker compiles mutants without the Verifiable analyzer, so it cannot see the Z3 proofs that check
Verifiable.Core on every build. This script applies each surviving or uncovered mutant to a scratch copy of
src/Verifiable.Core and builds that copy. The build proves the kernel with Verifiable.Analyzers.Bootstrap (the
frozen kernel), so a mutant in the live kernel cannot weaken its own check.

  refuted     a proof check failed (VER102, VER105, VER410, ...): the mutant is killed by proof
  undecided   only VER103/VER106 (the solver gave no answer): counted as a survivor
  proved      the build passed: a survivor
  invalid     the mutant does not compile (CS errors): left out of the score, as Stryker does

Usage: proofkill.py <mutation-report.json> <out.json> [--limit N]
Exit codes: 0 done, 3 bad input (the unmutated copy does not build).
"""
import json
import os
import re
import shutil
import subprocess
import sys

REPO = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
CORE = os.path.join(REPO, "src", "Verifiable.Core")
# Same depth as src/Verifiable.Core, so the project's relative references still resolve.
COPY = os.path.join(REPO, "src", ".proofkill-core")
UNDECIDED = {"VER103", "VER106"}


def build(with_references=False):
    """Build the copy; return the set of error IDs (empty when it passed). The first build also builds the projects it
    references (the contracts, the generators and the bootstrap analyzer); later builds reuse them."""
    extra = [] if with_references else ["-p:BuildProjectReferences=false"]
    r = subprocess.run(
        ["dotnet", "build", os.path.join(COPY, "Verifiable.Core.csproj"), "-c", "Release", "--no-restore",
         *extra, "-nologo", "-clp:ErrorsOnly", "-m:1"],
        capture_output=True, text=True, cwd=REPO)
    ids = set(re.findall(r"error ([A-Z]+[0-9]+):", r.stdout + r.stderr))
    if r.returncode != 0 and not ids:
        ids = {"BUILD"}
    return ids


def classify(ids):
    if not ids:
        return "proved"
    if any(i.startswith("CS") or i == "BUILD" for i in ids):
        return "invalid"
    if ids <= UNDECIDED:
        return "undecided"
    return "refuted"


def offset(text, pos):
    lines = text.split("\n")
    return sum(len(l) + 1 for l in lines[:pos["line"] - 1]) + pos["column"] - 1


def main():
    if len(sys.argv) < 3:
        print(__doc__, file=sys.stderr)
        return 3
    report, out = sys.argv[1], sys.argv[2]
    limit = int(sys.argv[sys.argv.index("--limit") + 1]) if "--limit" in sys.argv else None
    data = json.load(open(report, encoding="utf-8"))

    todo = []
    for path, f in data["files"].items():
        rel = os.path.relpath(os.path.abspath(path), CORE).replace(os.sep, "/")
        if rel.startswith("..") or rel.startswith("Proofs/"):
            continue
        for m in f["mutants"]:
            if m["status"] in ("Survived", "NoCoverage"):
                todo.append((rel, f.get("source"), m))
    todo.sort(key=lambda t: (t[0], t[2]["location"]["start"]["line"], t[2]["location"]["start"]["column"], str(t[2]["id"])))
    if limit is not None:
        todo = todo[:limit]

    shutil.rmtree(COPY, ignore_errors=True)
    shutil.copytree(CORE, COPY, ignore=shutil.ignore_patterns("bin", "obj"))
    results = []
    try:
        subprocess.run(["dotnet", "restore", os.path.join(COPY, "Verifiable.Core.csproj"), "-nologo", "-v", "q"],
                       check=True, capture_output=True, cwd=REPO)
        base = build(with_references=True)
        if base:
            print(f"[proofkill] the unmutated kernel copy does not build: {sorted(base)}", file=sys.stderr)
            return 3
        for i, (rel, source, m) in enumerate(todo, 1):
            target = os.path.join(COPY, rel)
            original = open(target, encoding="utf-8").read()
            if source is not None and source.replace("\r\n", "\n") != original:
                results.append({"id": m["id"], "file": rel, "status": "stale"})
                continue
            s, e = offset(original, m["location"]["start"]), offset(original, m["location"]["end"])
            try:
                with open(target, "w", encoding="utf-8") as fh:
                    fh.write(original[:s] + m["replacement"] + original[e:])
                ids = build()
            finally:
                with open(target, "w", encoding="utf-8") as fh:
                    fh.write(original)
            status = classify(ids)
            results.append({"id": m["id"], "file": rel, "line": m["location"]["start"]["line"],
                            "mutator": m["mutatorName"], "stryker": m["status"], "status": status,
                            "errors": sorted(ids), "replacement": " ".join(m["replacement"].split())[:100]})
            print(f"[proofkill] {i}/{len(todo)} {rel}:{m['location']['start']['line']} {m['mutatorName']}: {status}",
                  file=sys.stderr)
    finally:
        shutil.rmtree(COPY, ignore_errors=True)

    with open(out, "w", encoding="utf-8") as fh:
        json.dump({"schema": "verifiable-quality/proofkill@1", "mutants": results}, fh, indent=1, sort_keys=True)
        fh.write("\n")
    return 0


if __name__ == "__main__":
    sys.exit(main())
