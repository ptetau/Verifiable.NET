#!/usr/bin/env bash
# Gate: a PR that changes gate configuration needs the label quality-gate-change. Blocking.
# Inputs: QUALITY_LABELS (comma-separated PR labels; the workflow sets it), QUALITY_BASE or QUALITY_CHANGED_FILES.
source "$(dirname "${BASH_SOURCE[0]}")/lib.sh"

# Paths that define what the gates check. Keep in step with .github/CODEOWNERS.
GUARDED='^(\.editorconfig|.*/\.editorconfig|Directory\.Build\.props|Directory\.Build\.targets|build/quality/.*|\.config/dotnet-tools\.json|.*stryker-config\.json|\.github/workflows/quality\.yml|\.github/CODEOWNERS|\.semgrepignore|\.git-blame-ignore-revs|\.claude/settings\.json|\.githooks/.*|\.mcp\.json)$'

hits="$(changed_files | grep -E "$GUARDED" || true)"
if [ -z "$hits" ]; then say "passed (no gate configuration changed)"; exit 0; fi

case ",${QUALITY_LABELS:-}," in
  *,quality-gate-change,*) say "passed (gate configuration changed, label present):"; echo "$hits"; exit 0 ;;
esac
echo "$hits" >&2
fail "this PR changes gate configuration (files above). A maintainer must add the label quality-gate-change. Fix the code instead of the gate if you can."
