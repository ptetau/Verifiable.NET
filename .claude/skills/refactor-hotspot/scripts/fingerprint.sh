#!/usr/bin/env bash
# Proof-script fingerprint: runs the tests with an empty proof cache and lists the cache entries.
# The cache names each entry by the SHA-256 of its SMT script, so two runs give the same list only when
# every script is byte-identical. Run it on the base commit and after the change, then diff the two lists.
# Usage: fingerprint.sh OUT_DIR [dotnet test filter]     (after `dotnet build Verifiable.NET.sln -c Release`)
# Writes OUT_DIR/scripts.txt (the sorted entry names), OUT_DIR/tests.txt (each test and its outcome), OUT_DIR/test.log.
set -euo pipefail
out="${1:?usage: fingerprint.sh OUT_DIR [filter]}"; filter="${2:-}"
root="$(git rev-parse --show-toplevel)"
rm -rf "$out"; mkdir -p "$out/cache" "$out/trx"; chmod 700 "$out/cache"
args=(test "$root/Verifiable.NET.sln" -c Release --no-build --blame-hang-timeout 15m --blame-hang-dump-type none
      --logger trx --results-directory "$out/trx")
[ -z "$filter" ] || args+=(--filter "$filter")
code=0
VERIFIABLE_CACHE_DIR="$out/cache" dotnet "${args[@]}" > "$out/test.log" 2>&1 || code=$?
(cd "$out/cache" && ls | grep '\.cache$' | sort) > "$out/scripts.txt"
grep -ho '<UnitTestResult [^>]*' "$out"/trx/*.trx | sed -E 's/.*testName="([^"]*)".*outcome="([^"]*)".*/\2 \1/' | sort > "$out/tests.txt"
grep -E '^(Passed|Failed)!' "$out/test.log" || true
echo "[fingerprint] $(wc -l < "$out/scripts.txt") proof scripts, $(wc -l < "$out/tests.txt") test results, dotnet test exit $code"
exit "$code"
