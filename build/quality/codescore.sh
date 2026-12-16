#!/usr/bin/env bash
# Gate: no changed method got harder to read. codescore.py scores each method of the changed src/ C# files on nine
# structural metrics, as the BAML codequality command does (cognitive, cyclomatic, NPath, nesting, exits, lines,
# parameters, fan-in, fan-out), at the merge base with main and now, and reports each changed method before and after.
# Fails when a new method is over a limit below, or a method that is over a limit got worse in that metric. A method
# that was over a limit and did not get worse never fails, so old code does not block a change.
# Usage:
#   codescore.sh                  compare the changed src/ methods with the merge base
#   codescore.sh --rank [path]    print the 20 worst methods under a path (default src), by cognitive complexity
#   codescore.sh --canary         score canaries/codescore/Tangle.cs against the limits (the self-test; must fail)
#   codescore.sh --conform        check the C# adapter against its reference examples (the self-test; must pass)
source "$(dirname "${BASH_SOURCE[0]}")/lib.sh"
require_tool python3 "your OS package manager"
python3 -c "import tree_sitter, tree_sitter_c_sharp" 2>/dev/null \
  || { echo "[codescore] tool missing: the tree-sitter C# parser. Install: pip install -r build/quality/requirements.txt" >&2; exit 4; }
cd "$REPO_ROOT"

# cognitive 15 is S3776's limit and params 7 is S107's. NPath 200 is PMD's default. Nesting counts lambdas and
# ternaries as well as blocks, so its limit is one above S134's 3.
LIMITS="cognitive>15,nesting>4,npath>200,params>7"
SCORE=(python3 "$QUALITY_DIR/codescore.py" score)

code=0
case "${1:-}" in
  --rank)
    "${SCORE[@]}" "${2:-src}" --functions --all | head -24
    exit 0 ;;
  --canary)
    "${SCORE[@]}" "$CANARY_DIR/codescore/Tangle.cs" --functions --fail-on "$LIMITS" || code=$? ;;
  --conform)
    python3 "$QUALITY_DIR/codescore.py" conform --adapter "python3 $QUALITY_DIR/codescore_csharp.py" \
      "$CANARY_DIR/codescore/fixtures" || code=$? ;;
  "")
    mb="$(merge_base)"; [ -n "$mb" ] || { say "no merge base with main; nothing to compare"; exit 0; }
    "${SCORE[@]}" src --compare "$mb" --format md --fail-on "$LIMITS" > "$OUT_DIR/codescore.md" || code=$?
    summary < "$OUT_DIR/codescore.md" ;;
  *) echo "unknown option: $1" >&2; exit 3 ;;
esac

case "$code" in
  0) say "passed" ;;
  1) fail "a method is over a limit ($LIMITS) and is new or got worse (the 'over limit' lines above). Make it easier to read: guard clauses, a named helper for a real sub-step, fewer parameters. Do not split a method only to lower a number." ;;
  *) echo "[codescore] the scorer failed (exit $code)" >&2; exit 3 ;;
esac
