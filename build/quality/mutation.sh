#!/usr/bin/env bash
# Gate: Stryker.NET mutation score of the Verifiable.Core files this branch changed is at least 75 (break threshold in
# tests/Verifiable.Core.Tests/stryker-config.json; high 90, low 80).
# Usage:
#   mutation.sh                  mutate the Core files changed since the merge base with main (--since)
#   mutation.sh --file <path>    mutate one Core file, whatever changed (the self-test uses this)
#   mutation.sh --full           mutate all of Core (slow; for measuring)
# When no Core .cs file changed, it exits 0 at once. Reports: artifacts/quality/mutation/.
# Note: Stryker compiles mutants without the Verifiable analyzer, so a mutant that the Z3 proofs of Core would reject
# still counts as surviving when no test kills it.
source "$(dirname "${BASH_SOURCE[0]}")/lib.sh"
ensure_dotnet_tools
cd "$REPO_ROOT"

TEST_DIR="tests/Verifiable.Core.Tests"
MUT_DIR="$OUT_DIR/mutation"; rm -rf "$MUT_DIR"; mkdir -p "$MUT_DIR"
args=(stryker --config-file stryker-config.json --output "$MUT_DIR")

case "${1:-}" in
  --file)
    [ -n "${2:-}" ] || { echo "--file needs a path" >&2; exit 3; }
    args+=(--mutate "**/$(basename "$2")") ;;
  --full) ;;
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

report="$(find "$MUT_DIR" -name mutation-report.json | head -1)"
if [ -n "$report" ]; then
  python3 - "$report" <<'PY' | summary
import json, sys, collections
d = json.load(open(sys.argv[1], encoding="utf-8"))
print("### Mutation (Verifiable.Core)\n")
print("| File | Score | Killed | Survived | No coverage |\n| --- | --- | --- | --- | --- |")
survivors = []
for path, f in sorted(d["files"].items()):
    c = collections.Counter(m["status"] for m in f["mutants"])
    det = c["Killed"] + c["Timeout"]; valid = det + c["Survived"] + c["NoCoverage"]
    if valid == 0:
        continue
    name = path.split("/src/")[-1]
    print(f"| `{name}` | {100 * det / valid:.1f}% | {det} | {c['Survived']} | {c['NoCoverage']} |")
    for m in f["mutants"]:
        if m["status"] in ("Survived", "NoCoverage"):
            survivors.append((name, m["location"]["start"]["line"], m["mutatorName"], m["status"], m.get("replacement", "")))
if survivors:
    print(f"\nSurviving mutants (first 40 of {len(survivors)}); each is a change to the code that no test notices:\n")
    for name, line, mut, status, rep in survivors[:40]:
        print(f"- `{name}:{line}` {mut} ({status}): `{' '.join(rep.split())[:80]}`")
PY
fi

if [ "$code" -ne 0 ]; then
  if grep -q "below the break threshold\|lower than the break threshold\|Final mutation score is below" "$MUT_DIR/stryker.log"; then
    fail "mutation score below 75. Add tests that kill the surviving mutants listed above."
  fi
  tail -30 "$MUT_DIR/stryker.log" >&2
  echo "[mutation] Stryker failed (exit $code); log: $MUT_DIR/stryker.log" >&2; exit 3
fi
if grep -q "unable to calculate a mutation score" "$MUT_DIR/stryker.log"; then
  msg="Stryker tested no mutant (the change has no mutable code, or Stryker could not match the changed files; it cannot in a git worktree)."
  echo "::warning::mutation: $msg" >&2
  echo "$msg" | summary
fi
say "passed"
