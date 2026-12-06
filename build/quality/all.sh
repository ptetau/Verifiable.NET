#!/usr/bin/env bash
# Runs the quality gates locally, in the order CI runs them, and prints one line per gate.
# Usage: all.sh [--fast]   --fast skips the mutation gate (the slow one).
source "$(dirname "${BASH_SOURCE[0]}")/lib.sh"
cd "$REPO_ROOT"

FAST=0
for a in "$@"; do case "$a" in --fast) FAST=1 ;; *) echo "unknown option: $a" >&2; exit 3 ;; esac; done

GATES=(format ratchet semgrep devskim vulnerable complexity hotspots)
[ "$FAST" -eq 1 ] || GATES+=(mutation)

worst=0
for g in "${GATES[@]}"; do
  code=0
  "$QUALITY_DIR/$g.sh" >"$OUT_DIR/$g.log" 2>&1 || code=$?
  case "$code" in
    0) printf '%-11s passed\n' "$g" ;;
    4) printf '%-11s TOOL MISSING (see %s)\n' "$g" "$OUT_DIR/$g.log"; [ "$worst" -ge 1 ] || worst=4 ;;
    *) printf '%-11s FAILED (exit %s, see %s)\n' "$g" "$code" "$OUT_DIR/$g.log"; worst=1 ;;
  esac
done
exit "$worst"
