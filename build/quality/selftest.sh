#!/usr/bin/env bash
# Runs every gate on its canary (build/quality/canaries/<gate>/) and fails if a gate passes it.
# A gate that passes its canary has been weakened, or never worked. Blocking.
# Usage: selftest.sh [gate ...]   (no gate = all)
source "$(dirname "${BASH_SOURCE[0]}")/lib.sh"
cd "$REPO_ROOT"

# expect_fail <gate> <command ...>: the command must exit 1 (exit 4 = tool missing counts as a failure of the self-test too).
failures=0
expect_fail() {
  local gate="$1"; shift
  local code=0
  "$@" >"$OUT_DIR/selftest-$gate.log" 2>&1 || code=$?
  if [ "$code" -eq 1 ]; then echo "[selftest] ok    $gate rejects its canary"
  else echo "[selftest] FAIL  $gate exited $code on its canary (expected 1); log: $OUT_DIR/selftest-$gate.log" >&2; failures=$((failures+1)); fi
}
# expect_pass <gate> <command ...>: the command must exit 0 (used for "must not report" fixtures).
expect_pass() {
  local gate="$1"; shift
  local code=0
  "$@" >"$OUT_DIR/selftest-$gate.log" 2>&1 || code=$?
  if [ "$code" -eq 0 ]; then echo "[selftest] ok    $gate accepts its clean fixture"
  else echo "[selftest] FAIL  $gate exited $code on its clean fixture (expected 0); log: $OUT_DIR/selftest-$gate.log" >&2; failures=$((failures+1)); fi
}

Q=build/quality
C=$Q/canaries
want() { [ ${#GATES[@]} -eq 0 ] || [[ " ${GATES[*]} " == *" $1 "* ]]; }
GATES=("$@")

if want format; then
  expect_fail format "$Q/format.sh" "$C/format/BadIndent.cs"
fi
if want guard; then
  expect_fail guard env QUALITY_CHANGED_FILES="build/quality/baseline.json" QUALITY_LABELS="" "$Q/guard.sh"
  expect_pass guard-label env QUALITY_CHANGED_FILES="build/quality/baseline.json" QUALITY_LABELS="docs,quality-gate-change" "$Q/guard.sh"
  expect_fail guard-hook env QUALITY_CHANGED_FILES=".githooks/pre-commit" QUALITY_LABELS="" "$Q/guard.sh"
  expect_pass guard-other env QUALITY_CHANGED_FILES="src/Verifiable.Query/Program.cs" QUALITY_LABELS="" "$Q/guard.sh"
fi
if want ratchet; then
  expect_fail ratchet "$Q/ratchet.sh" --project "$C/ratchet/Canary.csproj" --baseline "$C/ratchet/baseline.json"
fi
if want semgrep; then
  expect_fail semgrep "$Q/semgrep.sh" "$C/semgrep/Gaming.cs" "$C/semgrep/Gaming.csproj"
  expect_pass semgrep-fixtures "$Q/semgrep.sh" "$C/semgrep/clean"
  expect_pass semgrep-rule-tests semgrep --test --metrics=off --disable-version-check "$Q/semgrep"
fi
if want devskim; then
  expect_fail devskim "$Q/devskim.sh" "$C/devskim"
fi
if want vulnerable; then
  expect_fail vulnerable "$Q/vulnerable.sh" "$C/vulnerable/Vulnerable.csproj"
fi
if want mutation; then
  # SolverPlumbingKernel.cs scored 8% when the gate started; until its tests improve it is the canary. If its score
  # ever passes 75, pick another file (or add build/quality/canaries/mutation/ with a weakly tested project).
  expect_fail mutation "$Q/mutation.sh" --file src/Verifiable.Core/SolverPlumbingKernel.cs
fi
if want complexity; then
  expect_fail complexity "$Q/complexity.sh" --canary complexity
  expect_fail complexity-growth "$Q/complexity.sh" --canary complexity-growth
fi
if want scaling; then
  expect_fail scaling "$Q/scaling.sh" --canary
fi
if want hook; then
  # The agent hook must reject a badly formatted C# file (exit 2 = message to the agent).
  hook_canary() {
    local code=0
    echo "{\"tool_input\":{\"file_path\":\"$REPO_ROOT/$C/format/BadIndent.cs\"}}" | QUALITY_HOOK_ALLOW_CANARY=1 "$Q/hook.sh" || code=$?
    [ "$code" -eq 2 ] && return 1 || return 0
  }
  expect_fail hook hook_canary
fi

[ "$failures" -eq 0 ] || fail "$failures gate(s) did not behave on their canary"
say "passed"
