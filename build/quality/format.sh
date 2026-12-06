#!/usr/bin/env bash
# Gate: whitespace formatting matches .editorconfig. Blocking.
# Usage: format.sh [--fix] [path ...]   (no path = the whole repository, minus external/ and the canaries)
source "$(dirname "${BASH_SOURCE[0]}")/lib.sh"
require_tool dotnet "https://dot.net/v1/dotnet-install.sh, or the SDK installer"

mode=(--verify-no-changes); [ "${1:-}" = "--fix" ] && { mode=(); shift; }
cd "$REPO_ROOT"
if [ $# -gt 0 ]; then
  rel=(); for f in "$@"; do rel+=("$(realpath --relative-to="$REPO_ROOT" "$f")"); done
  dotnet format whitespace . --folder "${mode[@]}" --include "${rel[@]}" || fail "formatting differs from .editorconfig. Fix: build/quality/format.sh --fix"
else
  dotnet format whitespace . --folder "${mode[@]}" --exclude external build/quality/canaries build/quality/semgrep \
    || fail "formatting differs from .editorconfig. Fix: build/quality/format.sh --fix"
fi
say "passed"
