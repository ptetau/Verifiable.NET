#!/usr/bin/env bash
# Gate: per analyzer rule, the number of findings does not rise above build/quality/baseline.json.
# Usage:
#   ratchet.sh                         build the solution, count findings, compare with the baseline
#   ratchet.sh --project <p> --baseline <b>   the same for one project and another baseline (the self-test uses this)
#   ratchet.sh --update                write the counts to baseline.json and regenerate ratchet.globalconfig
#                                      (gate configuration: the PR needs the label quality-gate-change)
# Counted: CA*, IDE*, S*, MA* findings, once per (rule, file, line, column); not VER*/CS* (the build enforces those).
source "$(dirname "${BASH_SOURCE[0]}")/lib.sh"
require_tool dotnet "https://dot.net/v1/dotnet-install.sh, or the SDK installer"
require_tool python3 "your OS package manager"

TARGET="Verifiable.NET.sln"; BASELINE="$QUALITY_DIR/baseline.json"; UPDATE=0
while [ $# -gt 0 ]; do
  case "$1" in
    --project) TARGET="$2"; shift 2 ;;
    --baseline) BASELINE="$2"; shift 2 ;;
    --update) UPDATE=1; shift ;;
    *) echo "unknown option: $1" >&2; exit 3 ;;
  esac
done
cd "$REPO_ROOT"

SARIF_DIR="$OUT_DIR/sarif"
GLOBALCONFIG="$QUALITY_DIR/ratchet.globalconfig"

# build_and_count [extra msbuild args...]: build with SARIF logs, then write counts.json and findings.json.
build_and_count() {
  rm -rf "$SARIF_DIR"; mkdir -p "$SARIF_DIR"
  say "building $TARGET with SARIF logs"
  if ! dotnet build "$TARGET" -c Release -m:1 --no-incremental -p:QualityGate=true -p:QualitySarif=true -p:QualitySarifDir="$SARIF_DIR" "$@" \
       >"$OUT_DIR/ratchet-build.log" 2>&1; then
    grep -E ": error " "$OUT_DIR/ratchet-build.log" | sort -u | head -40 >&2 || true
    fail "the build failed (log: $OUT_DIR/ratchet-build.log). A new kind of finding is an error: fix the code."
  fi
  python3 "$QUALITY_DIR/sarif_counts.py" "$SARIF_DIR" "$REPO_ROOT" --findings "$OUT_DIR/findings.json" > "$OUT_DIR/counts.json"
}

if [ "$UPDATE" -eq 1 ]; then
  # Some rules count differently once lowered to `suggestion`, so rebuild until ratchet.globalconfig stops changing.
  # TreatWarningsAsErrors=false: the update counts every finding and must not stop on the ones not yet lowered.
  for attempt in 1 2 3; do
    build_and_count -p:TreatWarningsAsErrors=false
    cp "$OUT_DIR/counts.json" "$BASELINE"
    python3 "$QUALITY_DIR/ratchet_compare.py" globalconfig "$BASELINE" > "$OUT_DIR/ratchet.globalconfig"
    if cmp -s "$OUT_DIR/ratchet.globalconfig" "$GLOBALCONFIG"; then
      say "wrote $BASELINE; ratchet.globalconfig is stable (pass $attempt)"; exit 0
    fi
    cp "$OUT_DIR/ratchet.globalconfig" "$GLOBALCONFIG"
  done
  fail "ratchet.globalconfig did not settle after 3 builds"
fi

build_and_count
# The report goes to the log and the job summary. `|| code=$?` keeps `set -e` from ending the script silently.
code=0
QUALITY_CHANGED="$(changed_files || true)" python3 "$QUALITY_DIR/ratchet_compare.py" compare "$BASELINE" "$OUT_DIR/counts.json" "$OUT_DIR/findings.json" > "$OUT_DIR/ratchet.md" || code=$?
cat "$OUT_DIR/ratchet.md"
[ -z "${GITHUB_STEP_SUMMARY:-}" ] || cat "$OUT_DIR/ratchet.md" >> "$GITHUB_STEP_SUMMARY"
[ "$code" -eq 0 ] || fail "finding counts went up (see above). Fix the new findings; do not edit the baseline."
say "passed"
