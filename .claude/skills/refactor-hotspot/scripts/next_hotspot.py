#!/usr/bin/env python3
"""Pick the next hotspot file from the code map, and the methods that hold most of its debt.

Usage: next_hotspot.py CODEMAP.json [--skip PATH]... [--share 0.8] [--scope src/]
Prints the file with the highest priority (debt x churn) under the scope that is not skipped, then its
methods in order of debt until they hold the given share of the debt of the file.
"""
import argparse
import json
import sys

parser = argparse.ArgumentParser()
parser.add_argument("codemap")
parser.add_argument("--skip", action="append", default=[], help="a file that is done or in progress")
parser.add_argument("--share", type=float, default=0.8)
parser.add_argument("--scope", default="src/")
args = parser.parse_args()

data = json.load(open(args.codemap, encoding="utf-8"))
files = [f for f in data["files"] if f["file"].startswith(args.scope) and f["file"] not in args.skip and f["debt"] > 0]
if not files:
    sys.exit("no file over a limit is left under " + args.scope)
target = max(files, key=lambda f: f["priority"])
methods = sorted((m for m in data["methods"] if m["file"] == target["file"] and m["debt"] > 0), key=lambda m: -m["debt"])

print(f"file      {target['file']}")
print(f"priority  {target['priority']}  debt {target['debt']}  commits {target['commits']}  over a limit {target['over']} of {target['methods']}")
print("scope:")
held = 0.0
for m in methods:
    if held >= args.share * target["debt"]:
        break
    held += m["debt"]
    print(f"  {m['line']:>5}-{m['end_line']:<5} debt {m['debt']:>6}  cognitive {m['cognitive']:>3}  npath {float(m['npath']):.1e}  "
          f"nesting {m['nesting']}  params {m['params']}  {m['label']}")
print(f"scope holds {held:.1f} of {target['debt']} debt")
