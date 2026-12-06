"""Structural checks on two ComplexityAnalysis snapshots, and a worst-first ranking.

  growth <base.json> <head.json> <limit>   exit 1 if a method that was already above <limit> cognitive complexity got
                                           more complex. (The S3776 count ratchet cannot see this: the count stays the
                                           same while one method grows.)
  rank <snapshot.json> [n]                 print the n methods with the highest cognitive complexity, worst first.
"""
import json, sys


def members(path):
    d = json.load(open(path, encoding="utf-8"))
    out = {}
    for p in d["Projects"]:
        for f in p["Files"]:
            for m in f.get("Members", []):
                cc = m.get("CognitiveComplexity", {})
                if cc.get("Status") == "known":
                    big = m.get("BigO", {})
                    out[m["StableId"]] = (cc["Value"], m["Location"]["FilePath"], m["Location"]["StartLine"],
                                          big.get("Value") if big.get("Status") == "known" else "Unknown",
                                          m.get("MaximumNestingDepth", {}).get("Value"))
    return out


def growth(base_path, head_path, limit):
    base, head = members(base_path), members(head_path)
    worse = sorted(((sid, base[sid][0], head[sid][0], head[sid][1], head[sid][2]) for sid in head
                    if sid in base and base[sid][0] > limit and head[sid][0] > base[sid][0]), key=lambda r: r[0])
    for sid, before, after, path, line in worse:
        print(f"- `{path}:{line}` `{sid}`: cognitive complexity {before} -> {after} (already above {limit}; it may only fall)")
    return 1 if worse else 0


def rank(path, n):
    rows = sorted(members(path).items(), key=lambda kv: (-kv[1][0], kv[0]))[:n]
    print("| # | Cognitive | Nesting | Big-O | Method | Location |\n| --- | --- | --- | --- | --- | --- |")
    for i, (sid, (cc, file, line, big, nest)) in enumerate(rows, 1):
        print(f"| {i} | {cc} | {nest} | {big} | `{sid.split('(')[0].removeprefix('M:')}` | `{file}:{line}` |")
    return 0


if __name__ == "__main__":
    if sys.argv[1] == "growth":
        sys.exit(growth(sys.argv[2], sys.argv[3], int(sys.argv[4])))
    sys.exit(rank(sys.argv[2], int(sys.argv[3]) if len(sys.argv) > 3 else 20))
