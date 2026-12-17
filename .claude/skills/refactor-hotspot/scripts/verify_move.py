#!/usr/bin/env python3
"""Checks a pure move: the lines of BEFORE equal the lines of AFTER plus the member lines of the NEW files.
Usage: verify_move.py BEFORE.cs AFTER.cs NEW.cs..."""
import sys
from collections import Counter
before = Counter(open(sys.argv[1]).read().split("\n"))
after = Counter(open(sys.argv[2]).read().split("\n"))
moved = Counter()
for p in sys.argv[3:]:
    ls = open(p).read().split("\n")
    start = ls.index("{") + 1
    end = len(ls) - 1 - ls[::-1].index("}")
    moved.update(ls[start:end])
    head = [l for l in ls[:start] if l and not l.startswith("using ")]
    print(p.split("/")[-1], "header:", head[:1], "+", len(head) - 1, "lines;", end - start, "member lines")
lost = before - (after + moved); extra = (after + moved) - before
lost.pop("", None); extra.pop("", None)
print("lines lost:", sum(lost.values()), "lines added:", sum(extra.values()))
for l in list(lost)[:5] + list(extra)[:5]: print("  ", l[:120])
sys.exit(1 if lost or extra else 0)
