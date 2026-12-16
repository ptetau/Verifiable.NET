#!/usr/bin/env bash
# Shared helpers for the quality-gate scripts. Source it; do not run it.
# Exit codes, the same on every gate (and the same meaning as in verifiable-query):
#   0 = passed   1 = the gate found a problem   3 = bad input   4 = a tool is missing
set -euo pipefail

QUALITY_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$QUALITY_DIR/../.." && pwd)"
CANARY_DIR="$QUALITY_DIR/canaries"
OUT_DIR="${QUALITY_OUT_DIR:-$REPO_ROOT/artifacts/quality}"
mkdir -p "$OUT_DIR"

gate_name() { basename "$0" .sh; }
say()  { echo "[$(gate_name)] $*"; }
fail() { echo "[$(gate_name)] FAIL: $*" >&2; exit 1; }

# require_tool <command> <one-line install hint>
require_tool() {
  if ! command -v "$1" >/dev/null 2>&1; then
    echo "[$(gate_name)] tool missing: $1. Install: $2" >&2
    exit 4
  fi
}

# The commit that the PR branched from. QUALITY_BASE overrides it (a ref or a SHA).
merge_base() {
  local base="${QUALITY_BASE:-}"
  if [ -z "$base" ]; then
    if git -C "$REPO_ROOT" rev-parse --verify -q origin/main >/dev/null; then base=origin/main
    elif git -C "$REPO_ROOT" rev-parse --verify -q main >/dev/null; then base=main
    else echo ""; return 0; fi
  fi
  git -C "$REPO_ROOT" merge-base "$base" HEAD 2>/dev/null || echo ""
}

# Files changed on this branch since the merge base, one per line. QUALITY_CHANGED_FILES overrides it.
changed_files() {
  if [ -n "${QUALITY_CHANGED_FILES:-}" ]; then printf '%s\n' $QUALITY_CHANGED_FILES; return 0; fi
  local mb; mb="$(merge_base)"
  [ -n "$mb" ] || return 0
  git -C "$REPO_ROOT" diff --name-only "$mb" HEAD
}

# Print Markdown to the log, and also append it to the GitHub job summary when there is one.
summary() {
  if [ -n "${GITHUB_STEP_SUMMARY:-}" ]; then tee -a "$GITHUB_STEP_SUMMARY"; else cat; fi
}

# The .NET tools pinned in .config/dotnet-tools.json.
ensure_dotnet_tools() {
  require_tool dotnet "https://dot.net/v1/dotnet-install.sh, or the SDK installer"
  (cd "$REPO_ROOT" && dotnet tool restore >/dev/null) || { echo "[$(gate_name)] dotnet tool restore failed" >&2; exit 4; }
}

# The codescore scorer (build/quality/codescore), built once and again only when its sources change. Sets CODESCORE.
ensure_codescore() {
  require_tool dotnet "https://dot.net/v1/dotnet-install.sh, or the SDK installer"
  local proj="$QUALITY_DIR/codescore" dll="$QUALITY_DIR/codescore/bin/Release/net10.0/codescore.dll"
  if [ ! -f "$dll" ] || [ -n "$(find "$proj" -maxdepth 1 \( -name '*.cs' -o -name '*.csproj' \) -newer "$dll" -print -quit)" ]; then
    dotnet build "$proj/Codescore.csproj" -c Release --nologo -v quiet >"$OUT_DIR/codescore-build.log" 2>&1 \
      || { tail -20 "$OUT_DIR/codescore-build.log" >&2; echo "[$(gate_name)] the scorer did not build" >&2; exit 3; }
    touch "$dll"
  fi
  CODESCORE=(dotnet "$dll")
}
