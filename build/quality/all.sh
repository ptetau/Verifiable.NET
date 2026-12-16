#!/usr/bin/env bash
# Runs the quality gates locally, in the order CI runs them, and prints one line per gate.
# Usage:
#   all.sh            every gate
#   all.sh --fast     every gate except mutation (the slow one)
#   all.sh --staged   the pre-commit set, in seconds: formatting of staged C# files, Semgrep on uncommitted changes
source "$(dirname "${BASH_SOURCE[0]}")/lib.sh"
cd "$REPO_ROOT"

FAST=0
for a in "$@"; do
  case "$a" in
    --fast) FAST=1 ;;
    --staged)
      mapfile -t staged < <(git diff --cached --name-only --diff-filter=ACMR -- '*.cs' \
        | grep -vE '^(external|build/quality/canaries|build/quality/semgrep)/' || true)
      code=0
      if [ ${#staged[@]} -gt 0 ]; then "$QUALITY_DIR/format.sh" "${staged[@]}" || code=$?; fi
      if command -v semgrep >/dev/null 2>&1; then "$QUALITY_DIR/semgrep.sh" --uncommitted || code=$?
      else echo "[pre-commit] semgrep not installed; skipped (pip install -r build/quality/requirements.txt)"; fi
      exit "$code" ;;
    *) echo "unknown option: $a" >&2; exit 3 ;;
  esac
done

GATES=(format ratchet semgrep devskim vulnerable complexity codescore scaling hotspots codemap architecture)
[ "$FAST" -eq 1 ] || GATES+=(mutation)

# The architecture rules are a test project; run them like a gate.
architecture() { dotnet test "$REPO_ROOT/tests/Verifiable.Architecture.Tests" -c Release; }

worst=0
for g in "${GATES[@]}"; do
  code=0
  if [ "$g" = architecture ]; then architecture >"$OUT_DIR/$g.log" 2>&1 || code=$?
  else "$QUALITY_DIR/$g.sh" >"$OUT_DIR/$g.log" 2>&1 || code=$?; fi
  case "$code" in
    0) printf '%-13s passed\n' "$g" ;;
    4) printf '%-13s TOOL MISSING (see %s)\n' "$g" "$OUT_DIR/$g.log"; [ "$worst" -ge 1 ] || worst=4 ;;
    *) printf '%-13s FAILED (exit %s, see %s)\n' "$g" "$code" "$OUT_DIR/$g.log"; worst=1 ;;
  esac
done
exit "$worst"
