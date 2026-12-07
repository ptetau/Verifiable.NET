#!/usr/bin/env bash
# Gate: Stryker.NET mutation score of the Verifiable.Core files this branch changed is at least 75 (break threshold in
# tests/Verifiable.Core.Tests/stryker-config.json; high 90, low 80).
# Usage:
#   mutation.sh                  mutate the Core files changed since the merge base with main (--since)
#   mutation.sh --file <path>    mutate one Core file, whatever changed (the self-test uses this)
#   mutation.sh --full           mutate all of Core (for measuring)
#   mutation.sh --canary         run on canaries/mutation (a library with a deliberately weak test); must fail
# When no Core .cs file changed, it exits 0 at once. Reports: artifacts/quality/mutation/.
# Stryker compiles mutants without the Verifiable analyzer, so it cannot see the Z3 proofs. proofkill.py re-proves the
# kernel with each mutant no test caught; a mutant the proof rejects counts as killed. The score is
# (killed by a test + killed by a proof) / (mutants that compile). Proofs/ and Spec.* calls are not mutated: they are
# not in the shipped code (stryker-config.json).
source "$(dirname "${BASH_SOURCE[0]}")/lib.sh"
ensure_dotnet_tools
cd "$REPO_ROOT"

TEST_DIR="tests/Verifiable.Core.Tests"
PROOF=1
MUT_DIR="$OUT_DIR/mutation"; rm -rf "$MUT_DIR"; mkdir -p "$MUT_DIR"
args=(stryker --config-file stryker-config.json --output "$MUT_DIR")

case "${1:-}" in
  --file)
    [ -n "${2:-}" ] || { echo "--file needs a path" >&2; exit 3; }
    args+=(--mutate "**/$(basename "$2")") ;;
  --full) ;;
  --canary) TEST_DIR="$QUALITY_DIR/canaries/mutation/Tests"; PROOF=0 ;;
  "")
    changed="$(changed_files | grep -E '^src/Verifiable\.Core/.*\.cs$' || true)"
    if [ -z "$changed" ]; then
      say "no Verifiable.Core source file changed; nothing to mutate"
      echo "### Mutation (Verifiable.Core)"$'\n\n'"No Core source file changed." | summary
      exit 0
    fi
    say "mutating the changed Core files:"; echo "$changed"
    args+=(--since:"$(merge_base)") ;;
  *) echo "unknown option: $1" >&2; exit 3 ;;
esac

code=0
(cd "$TEST_DIR" && dotnet "${args[@]}") > "$MUT_DIR/stryker.log" 2>&1 || code=$?
grep -E "final mutation score|mutants created|got status|Time Elapsed" "$MUT_DIR/stryker.log" || true
if [ "$code" -ne 0 ]; then
  tail -30 "$MUT_DIR/stryker.log" >&2
  echo "[mutation] Stryker failed (exit $code); log: $MUT_DIR/stryker.log" >&2; exit 3
fi

report="$(find "$MUT_DIR" -name mutation-report.json | head -1)"
if [ -n "$report" ]; then
  # A mutant no test caught still counts as killed when the kernel's own proof rejects it (proofkill.py).
  if [ "$PROOF" -eq 1 ]; then
    say "re-proving the kernel with each mutant no test caught"
    python3 "$QUALITY_DIR/proofkill.py" "$report" "$MUT_DIR/proofkill.json" 2> "$MUT_DIR/proofkill.log" \
      || { tail -20 "$MUT_DIR/proofkill.log" >&2; echo "[mutation] proofkill failed; log: $MUT_DIR/proofkill.log" >&2; exit 3; }
  else
    echo '{"mutants": []}' > "$MUT_DIR/proofkill.json"
  fi
  python3 "$QUALITY_DIR/mutation_score.py" "$report" "$MUT_DIR/proofkill.json" > "$MUT_DIR/score.md" || code=$?
  summary < "$MUT_DIR/score.md"
  [ "$code" -eq 0 ] || fail "combined mutation score below 75. Add tests in tests/Verifiable.Core.Tests that kill the survivors listed above."
fi

if grep -q "unable to calculate a mutation score" "$MUT_DIR/stryker.log"; then
  msg="Stryker tested no mutant (the change has no mutable code, or Stryker could not match the changed files; it cannot in a git worktree)."
  echo "::warning::mutation: $msg" >&2
  echo "$msg" | summary
fi
say "passed"
