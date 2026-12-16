#!/usr/bin/env bash
# Report: a map of the code base and its quality hotspots, to choose what to repair first. Advisory: it fails only
# when a file does not parse (exit 3). Scores every method under the paths with the codescore scorer, then ranks
#   - projects, by the debt of their methods,
#   - files, by debt x how often the file changed in the last year,
#   - methods, the same way, with all their metrics.
# Debt is how far a method is over the limits of the codescore gate (0 = under every limit).
# Writes artifacts/quality/codemap.md (also to the job summary) and codemap.json (every file and method, ranked).
# Usage: codemap.sh [--top N] [path ...]    (default: the top 30 of src, tests and samples; about 3 seconds)
source "$(dirname "${BASH_SOURCE[0]}")/lib.sh"
ensure_codescore
cd "$REPO_ROOT"

top=30
if [ "${1:-}" = "--top" ]; then top="${2:?--top needs a number}"; shift 2; fi
case "${1:-}" in --*) echo "unknown option: $1" >&2; exit 3 ;; esac

code=0
# The break-it corpus is deliberately wrong programs that the analyzer tests read. Data, not code.
"${CODESCORE[@]}" map --top "$top" --exclude tests/Verifiable.Analyzers.Tests/Soundness/Corpus/ \
  --json "$OUT_DIR/codemap.json" "$@" > "$OUT_DIR/codemap.md" || code=$?
summary < "$OUT_DIR/codemap.md"
[ "$code" -eq 0 ] || { echo "[codemap] a file did not parse (the 'not scored' lines above)" >&2; exit 3; }
say "wrote $OUT_DIR/codemap.md and $OUT_DIR/codemap.json"
