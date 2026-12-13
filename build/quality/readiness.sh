#!/usr/bin/env bash
# Gate (advisory, never on pull requests): is Verifiable.NET ready, by the bar in docs/readiness.md and the targets in
# readiness.json? Exit 0 only when every criterion passed. A criterion with no report is "not measured" and fails.
# Usage:
#   readiness.sh                       check the facts in the repository and the reports already in artifacts/quality/readiness
#   readiness.sh --run                 first measure what has a tool today (corpus, Core mutation, build cost, attestation), then check
#   readiness.sh --only <id>           check one criterion (repeatable)
#   readiness.sh --targets <file>      check against other targets (the self-test uses this)
# Reports: artifacts/quality/readiness/ (result.json, and the report of each measurement).
source "$(dirname "${BASH_SOURCE[0]}")/lib.sh"
require_tool python3 "your OS package manager"
cd "$REPO_ROOT"

TARGETS="$QUALITY_DIR/readiness.json"
REPORTS="$OUT_DIR/readiness"
RUN=0
only=()
while [ $# -gt 0 ]; do
  case "$1" in
    --run) RUN=1; shift ;;
    --only) [ -n "${2:-}" ] || { echo "--only needs a criterion" >&2; exit 3; }; only+=(--only "$2"); shift 2 ;;
    --targets) [ -f "${2:-}" ] || { echo "--targets needs a file" >&2; exit 3; }; TARGETS="$2"; shift 2 ;;
    *) echo "unknown option: $1" >&2; exit 3 ;;
  esac
done
mkdir -p "$REPORTS"

if [ "$RUN" -eq 1 ]; then
  require_tool dotnet "https://dot.net"
  # Each measurement may fail; its report still records the result, and the check below judges it.
  say "corpus: SoundnessCorpusTests"
  rm -f "$REPORTS/corpus.trx"
  dotnet test tests/Verifiable.Analyzers.Tests -c Release --filter "FullyQualifiedName~SoundnessCorpusTests" \
    --logger "trx;LogFileName=corpus.trx" --results-directory "$REPORTS" > "$REPORTS/corpus.log" 2>&1 || true

  say "mutation: all of Verifiable.Core"
  rm -f "$REPORTS/mutation-core.md"
  "$QUALITY_DIR/mutation.sh" --full > "$REPORTS/mutation.log" 2>&1 || true
  [ -f "$OUT_DIR/mutation/score.md" ] && cp "$OUT_DIR/mutation/score.md" "$REPORTS/mutation-core.md"

  say "build cost: samples, analyzers off and on"
  rm -f "$REPORTS/build-cost.json"
  python3 "$QUALITY_DIR/readiness.py" build-cost "$REPO_ROOT" "$REPORTS" > "$REPORTS/build-cost.log" 2>&1 || true

  say "evidence: verifiable-query attest on the samples"
  code=0
  dotnet run --project src/Verifiable.Query -c Release -f net10.0 -- attest Verifiable.Samples.slnf \
    --out "$REPORTS/attestation.json" > "$REPORTS/attest.log" 2>&1 || code=$?
  echo "$code" > "$REPORTS/attest.exit"
fi

code=0
python3 "$QUALITY_DIR/readiness.py" check "$REPO_ROOT" "$TARGETS" "$REPORTS" "${only[@]}" > "$REPORTS/result.md" || code=$?
summary < "$REPORTS/result.md"
case "$code" in
  0) say "passed: ready" ;;
  1) fail "not ready. Each failed or unmeasured criterion is listed above; docs/readiness.md says how to measure it." ;;
  *) exit "$code" ;;
esac
