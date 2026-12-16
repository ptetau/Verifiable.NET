#!/usr/bin/env python3
"""Moved-line audit: audit.py OLD NEW. Lists added lines that are not moved lines, and removed lines that vanished."""
import sys, collections
def lines(p): return [l.strip() for l in open(p, encoding='utf-8') if l.strip()]
old, new = collections.Counter(lines(sys.argv[1])), collections.Counter(lines(sys.argv[2]))
trivial = {'{', '}', 'return true;', 'return false;', 'result = null!;'}
added = [(l, n) for l, n in (new - old).items() if l not in trivial]
lost = [(l, n) for l, n in (old - new).items() if l not in trivial]
print(f"== added lines that are not moves: {sum(n for _, n in added)}")
for l, n in sorted(added): print(f"+{n if n > 1 else ''} {l[:230]}")
print(f"== removed lines that do not reappear: {sum(n for _, n in lost)}")
for l, n in sorted(lost): print(f"-{n if n > 1 else ''} {l[:230]}")
