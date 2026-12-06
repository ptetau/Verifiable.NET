#!/usr/bin/env bash
# Enables the repository's git hooks (.githooks/), which run the fast quality gates before each commit.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."
git config core.hooksPath .githooks
chmod +x .githooks/* build/quality/*.sh
echo "Git hooks enabled (.githooks/). Disable with: git config --unset core.hooksPath"
