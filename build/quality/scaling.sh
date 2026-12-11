#!/usr/bin/env bash
# Gate (advisory): how the verifier's cost grows with the size of the program it checks. For each shape in scaling.py
# it checks generated programs of size 8, 16 and 32 with verifiable-query and fits the growth exponent of the number of
# solver queries and of the total Z3 work. Fails when an exponent exceeds its limit in scaling-baseline.json (the
# measured value plus a margin), or a generated program is not proved. Wall time is reported, never gated: it is noisy.
# Both counters are deterministic for a pinned Z3, so two runs on one commit agree. About a minute after the build.
# Usage:
#   scaling.sh            measure and compare with the baseline
#   scaling.sh --update   rewrite scaling-baseline.json from this run (a gate-configuration change: needs the label)
#   scaling.sh --canary   measure the self-test shape, whose program grows with n squared; it must fail
source "$(dirname "${BASH_SOURCE[0]}")/lib.sh"
require_tool python3 "your OS package manager"
require_tool dotnet "https://dot.net"
cd "$REPO_ROOT"

BASELINE="$QUALITY_DIR/scaling-baseline.json"
DLL="src/Verifiable.Query/bin/Release/net10.0/Verifiable.Query.dll"
dotnet build src/Verifiable.Query -c Release -f net10.0 -nologo -v q > "$OUT_DIR/scaling-build.log" 2>&1 \
  || { tail -20 "$OUT_DIR/scaling-build.log" >&2; echo "[scaling] could not build verifiable-query" >&2; exit 3; }

OUT="$OUT_DIR/scaling.json"
extra=(); [ "${1:-}" = "--canary" ] && extra=(--canary)
python3 "$QUALITY_DIR/scaling.py" run "$DLL" "$OUT" "${extra[@]}" || exit 3

if [ "${1:-}" = "--update" ]; then
  python3 "$QUALITY_DIR/scaling.py" baseline "$OUT" "$BASELINE"
  say "wrote $BASELINE"; exit 0
fi
code=0
python3 "$QUALITY_DIR/scaling.py" compare "$BASELINE" "$OUT" > "$OUT_DIR/scaling.md" || code=$?
summary < "$OUT_DIR/scaling.md"
[ "$code" -eq 0 ] || fail "the verifier's cost grows faster than before for a shape marked in bold above. Find the change that made it grow (scaling.py lists the shapes); do not raise the limit."
say "passed"
