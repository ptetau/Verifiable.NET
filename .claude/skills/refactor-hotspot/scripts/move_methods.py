#!/usr/bin/env python3
"""Moves one contiguous run of members of a partial class to a new partial file of the same class.

Usage: move_methods.py MAIN.cs NEW.cs FIRST STOP SUMMARY
  FIRST   text that occurs in exactly one line: the declaration line of the first member to move
  STOP    text that occurs in exactly one line: the declaration line of the first member that stays
  SUMMARY one sentence for the <summary> of the new file's class declaration

The run starts at the doc comment above FIRST and ends just before the doc comment above STOP. The lines are moved
byte for byte. The new file gets the using directives of MAIN.cs, its namespace line and its class declaration line.
"""
import sys


def find_one(lines, text):
    hits = [i for i, l in enumerate(lines) if text in l]
    if len(hits) != 1:
        sys.exit(f"'{text}' occurs in {len(hits)} lines; it must occur in exactly one")
    return hits[0]


def doc_start(lines, i):
    """The first line of the doc comment / attribute block directly above line i."""
    j = i
    while j > 0 and lines[j - 1].lstrip().startswith(("///", "[")):
        j -= 1
    return j


def main():
    main_path, new_path, first, stop, summary = sys.argv[1:6]
    lines = open(main_path, encoding="utf-8").read().split("\n")
    start = doc_start(lines, find_one(lines, first))
    end = doc_start(lines, find_one(lines, stop))
    if not start < end:
        sys.exit("FIRST must come before STOP")
    if lines[start - 1].strip() != "" or lines[end - 1].strip() != "":
        sys.exit("expected a blank line before the run and before STOP")
    moved = lines[start:end - 1]          # without the blank line that separates the run from STOP
    rest = lines[:start] + lines[end:]    # the blank line before the run now separates its neighbours
    usings = [l for l in lines if l.startswith("using ")]
    namespace = next(l for l in lines if l.startswith("namespace "))
    class_line = next(l for l in lines if " partial class " in l and not l.startswith(" "))
    new = usings + ["", namespace, "", f"/// <summary>{summary}</summary>",
                    class_line, "{"] + moved + ["}", ""]
    open(new_path, "w", encoding="utf-8").write("\n".join(new))
    open(main_path, "w", encoding="utf-8").write("\n".join(rest))
    print(f"moved {len(moved)} lines ({start + 1}..{end - 1}) to {new_path}")


if __name__ == "__main__":
    main()
