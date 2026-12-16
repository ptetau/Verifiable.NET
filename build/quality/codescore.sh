#!/usr/bin/env bash
# Gate: no method that the change touches got harder to read. The scorer (build/quality/codescore, on the Roslyn
# parser) gives eight structural metrics for a method, as the BAML codequality command does: cognitive complexity,
# cyclomatic complexity, NPath, nesting, exits, lines, parameters and fan-out. codescore-metrics.md gives the rules.
# It parses only the changed C# files and measures only the methods with a changed line, at the merge base with main
# and now, so a run takes well under a second (the first run also builds the scorer).
# Fails when a touched method is over a limit below and is new, or got worse in that metric. A method that was over a
# limit and did not get worse in it never fails, so old code does not block a change.
# Usage:
#   codescore.sh [path ...]     compare the touched methods under the paths (default: src and the scorer itself)
#   codescore.sh --rank [path]  print the 20 worst methods under a path (default src); codemap.sh gives the full map
#   codescore.sh --canary       the self-test: a new method over every limit must fail
#   codescore.sh --conform      the self-test: the scorer gives the hand-computed value for each metric rule
#   codescore.sh --test         the self-test: which methods a change touches, and what each is compared with
source "$(dirname "${BASH_SOURCE[0]}")/lib.sh"
ensure_codescore
cd "$REPO_ROOT"

# cognitive 15 is S3776's limit and params 7 is S107's. NPath 200 is PMD's default. Nesting counts lambdas and
# ternaries as well as blocks, so its limit is one above S134's 3.
LIMITS="cognitive>15,nesting>4,npath>200,params>7"

code=0
case "${1:-}" in
  --rank)
    "${CODESCORE[@]}" map --top 20 --limits "$LIMITS" "${2:-src}" | sed -n '/^#### Hotspot methods/,$p'
    exit 0 ;;
  --conform)
    "${CODESCORE[@]}" conform "$CANARY_DIR/codescore/fixtures" || code=$? ;;
  --test)
    require_tool python3 "your OS package manager"
    python3 "$QUALITY_DIR/codescore_test.py" || code=$? ;;
  --canary)
    # A repository whose only change adds canaries/codescore/Tangle.cs.
    tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
    git -C "$tmp" init -q -b main
    git -C "$tmp" -c user.name=canary -c user.email=canary@example.com -c commit.gpgsign=false commit -q --allow-empty -m base
    mkdir "$tmp/src"; cp "$CANARY_DIR/codescore/Tangle.cs" "$tmp/src/"
    (cd "$tmp" && "${CODESCORE[@]}" gate --base main --limits "$LIMITS" src) || code=$? ;;
  --*) echo "unknown option: $1" >&2; exit 3 ;;
  *)
    mb="$(merge_base)"; [ -n "$mb" ] || { say "no merge base with main; nothing to compare"; exit 0; }
    paths=("$@"); [ ${#paths[@]} -gt 0 ] || paths=(src build/quality/codescore)
    "${CODESCORE[@]}" gate --base "$mb" --limits "$LIMITS" "${paths[@]}" > "$OUT_DIR/codescore.md" || code=$?
    summary < "$OUT_DIR/codescore.md" ;;
esac

case "$code" in
  0) say "passed" ;;
  1) fail "see above. For an 'over limit' line: make the method easier to read (guard clauses, a named helper for a real sub-step, fewer parameters). Do not split a method only to lower a number." ;;
  *) echo "[codescore] no answer (exit $code): see the 'not scored' lines above" >&2; exit 3 ;;
esac
