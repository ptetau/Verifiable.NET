#!/usr/bin/env bash
# Gate: Semgrep anti-gaming rules (build/quality/semgrep/): new suppressions, new <NoWarn>, empty catch blocks,
# tautological asserts (errors); new [Unverifiable] and new skipped tests (warnings, reported but never failing).
# Usage:
#   semgrep.sh            report only findings that are new since the merge base with main (--baseline-commit)
#   semgrep.sh --all      report every finding in the repository
#   semgrep.sh --uncommitted   report only findings in changes not yet committed (the pre-commit hook uses this)
#   semgrep.sh <path...>  scan only these paths, no baseline (the self-test uses this)
# Known gap: Semgrep cannot parse a few test files that use the newest C# syntax; it skips them.
source "$(dirname "${BASH_SOURCE[0]}")/lib.sh"
require_tool semgrep "pip install -r build/quality/requirements.txt"
require_tool python3 "your OS package manager"
cd "$REPO_ROOT"

args=(scan --config "$QUALITY_DIR/semgrep" --metrics=off --disable-version-check --quiet
      --sarif-output="$OUT_DIR/semgrep.sarif" --json-output="$OUT_DIR/semgrep.json")
targets=(.)
if [ "${1:-}" = "--all" ]; then
  shift
elif [ "${1:-}" = "--uncommitted" ]; then
  shift
  args+=(--baseline-commit "$(git rev-parse HEAD)")
elif [ $# -gt 0 ]; then
  targets=("$@")
else
  mb="$(merge_base)"
  if [ -n "$mb" ] && [ "$mb" != "$(git rev-parse HEAD)" ]; then
    args+=(--baseline-commit "$mb")
    say "reporting findings new since $(git rev-parse --short "$mb")"
  else
    say "no merge base with main (or on main itself): reporting every finding"
  fi
fi

code=0
semgrep "${args[@]}" "${targets[@]}" >/dev/null 2>"$OUT_DIR/semgrep.err" || code=$?
if [ "$code" -ne 0 ] && [ "$code" -ne 1 ]; then
  cat "$OUT_DIR/semgrep.err" >&2
  echo "[semgrep] semgrep itself failed (exit $code)" >&2; exit 3
fi

python3 - "$OUT_DIR/semgrep.json" <<'PY' | summary
import json, sys
results = json.load(open(sys.argv[1], encoding="utf-8"))["results"]
errors = [r for r in results if r["extra"]["severity"] == "ERROR"]
warnings = [r for r in results if r["extra"]["severity"] != "ERROR"]
print("### Semgrep anti-gaming rules\n")
if not results:
    print("No new finding.")
for title, rows in (("Errors (fail the gate)", errors), ("Warnings (explain in the PR)", warnings)):
    if rows:
        print(f"**{title}**\n")
        for r in rows:
            rule = r["check_id"].rsplit(".", 2)[-2] + "." + r["check_id"].rsplit(".", 1)[-1]
            msg = " ".join(r["extra"]["message"].split())
            print(f"- `{r['path']}:{r['start']['line']}` {rule}: {msg}")
        print()
open(sys.argv[1] + ".errors", "w").write(str(len(errors)))
PY
n="$(cat "$OUT_DIR/semgrep.json.errors")"
[ "$n" -eq 0 ] || fail "$n new anti-gaming finding(s) (see above). Fix the code; do not suppress."
say "passed"
