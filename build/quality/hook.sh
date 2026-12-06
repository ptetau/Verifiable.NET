#!/usr/bin/env bash
# Agent hook (Claude Code PostToolUse on Edit/Write): checks the formatting of the C# file just edited, in seconds.
# Reads the hook's JSON on stdin. Exit 2 sends the message back to the agent; exit 0 otherwise.
# Without the .NET SDK (some cloud containers) it does nothing.
set -uo pipefail
QUALITY_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$QUALITY_DIR/../.." && pwd)"

file="$(python3 -c 'import json,sys; print(json.load(sys.stdin).get("tool_input",{}).get("file_path",""))' 2>/dev/null || true)"
case "$file" in
  *.cs) ;;
  *) exit 0 ;;
esac
[ -f "$file" ] || exit 0
rel="$(realpath --relative-to="$REPO_ROOT" "$file" 2>/dev/null || echo "$file")"
case "$rel" in
  ../*|external/*|build/quality/semgrep/*) exit 0 ;;
  build/quality/canaries/*) [ -n "${QUALITY_HOOK_ALLOW_CANARY:-}" ] || exit 0 ;;
esac
command -v dotnet >/dev/null 2>&1 || exit 0

dir="$(dirname "$file")"
if ! out="$(dotnet format whitespace "$dir" --folder --verify-no-changes --include "$(basename "$file")" 2>&1)"; then
  {
    echo "Formatting of $rel does not match .editorconfig:"
    echo "$out" | head -10
    echo "Fix: build/quality/format.sh --fix $rel"
  } >&2
  exit 2
fi
exit 0
