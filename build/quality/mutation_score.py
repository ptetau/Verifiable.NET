#!/usr/bin/env python3
"""Combined mutation score: (killed by a test + killed by a proof) / (mutants that compile).

Usage: mutation_score.py <mutation-report.json> <proofkill.json>   Prints Markdown. Exit 1 below the break threshold.
"""
import collections
import json
import sys

BREAK = 75.0

report = json.load(open(sys.argv[1], encoding="utf-8"))
proof = {str(m["id"]): m for m in json.load(open(sys.argv[2], encoding="utf-8"))["mutants"]}
rows, survivors = [], []
total = collections.Counter()
for path, f in sorted(report["files"].items()):
    c = collections.Counter()
    for m in f["mutants"]:
        st = m["status"]
        if st in ("Killed", "Timeout"):
            c["test"] += 1
        elif st in ("Survived", "NoCoverage"):
            p = proof.get(str(m["id"]), {}).get("status")
            if p == "refuted":
                c["proof"] += 1
            elif p == "invalid":
                continue
            else:
                c["left"] += 1
                survivors.append((path.split("/src/")[-1], m["location"]["start"]["line"], m["mutatorName"], p or "not re-proved",
                                  " ".join(m.get("replacement", "").split())[:80]))
    valid = c["test"] + c["proof"] + c["left"]
    if valid:
        rows.append((path.split("/src/")[-1], c, valid))
        total += c
valid = total["test"] + total["proof"] + total["left"]
score = 100.0 * (total["test"] + total["proof"]) / valid if valid else 100.0
print("### Mutation (Verifiable.Core)\n")
print(f"Combined score **{score:.1f}%** (break {BREAK:.0f}): {total['test']} killed by a test, {total['proof']} killed by a proof, "
      f"{total['left']} survived, of {valid}.\n")
print("| File | Score | By test | By proof | Survived |\n| --- | --- | --- | --- | --- |")
for name, c, v in rows:
    print(f"| `{name}` | {100.0 * (c['test'] + c['proof']) / v:.1f}% | {c['test']} | {c['proof']} | {c['left']} |")
if survivors:
    print(f"\nSurvivors (first 40 of {len(survivors)}): changes that neither a test nor a proof notices.\n")
    for name, line, mut, p, rep in survivors[:40]:
        print(f"- `{name}:{line}` {mut} (proof: {p}): `{rep}`")
sys.exit(0 if score >= BREAK else 1)
