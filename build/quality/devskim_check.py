"""Compares a DevSkim SARIF log with the reviewed allow-list in devskim-allowed.json.

A finding is (rule, file, the trimmed text it matched); line numbers are left out, so moving code does not break it.
Error-level findings that are not on the list fail the gate. Notes are listed but never fail it.
Usage: python3 devskim_check.py <devskim.sarif> <devskim-allowed.json>
"""
import json, sys


def key(rule, path, text):
    return f"{rule}|{path}|{' '.join(text.split())}"


def main(sarif_path, allowed_path):
    results = json.load(open(sarif_path, encoding="utf-8-sig"))["runs"][0]["results"]
    allowed = {key(a["rule"], a["file"], a["match"]) for a in json.load(open(allowed_path, encoding="utf-8"))["allowed"]}
    new, notes, seen = [], [], set()
    for r in results:
        loc = r["locations"][0]["physicalLocation"]
        path = loc["artifactLocation"]["uri"].removeprefix("./")
        text = loc["region"].get("snippet", {}).get("text", "")
        k = key(r["ruleId"], path, text)
        if k in seen:
            continue  # DevSkim reports some matches twice
        seen.add(k)
        row = (r["ruleId"], path, loc["region"]["startLine"], r["message"]["text"], " ".join(text.split()))
        if r.get("level") == "error" and k not in allowed:
            new.append(row)
        elif r.get("level") != "error":
            notes.append(row)
    print("### DevSkim security patterns\n")
    if new:
        print("**New findings (fail the gate)**\n")
        for rule, path, line, msg, text in new:
            print(f"- `{path}:{line}` {rule}: {msg} (`{text[:80]}`)")
    else:
        print("No new error-level finding.")
    if notes:
        print(f"\n{len(notes)} note-level finding(s) (review, never fail): " + ", ".join(sorted({n[0] for n in notes})))
    return 1 if new else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1], sys.argv[2]))
