#!/usr/bin/env bash
# Gate: DevSkim security anti-patterns (weak crypto, hard-coded secrets, injection sinks) in src/ and samples/.
# Fails on an error-level finding that is not in the reviewed allow-list devskim-allowed.json. Writes
# artifacts/quality/devskim.sarif, which CI uploads to code scanning. DevSkim's own `// DevSkim: ignore` comments are
# disabled (-d), so a finding cannot be silenced in the source.
# Usage: devskim.sh [path ...]   (default: src samples)
source "$(dirname "${BASH_SOURCE[0]}")/lib.sh"
ensure_dotnet_tools
require_tool python3 "your OS package manager"
cd "$REPO_ROOT"
export DOTNET_ROLL_FORWARD=Major   # the tool targets an older runtime than the SDK in CI

paths=("$@"); [ ${#paths[@]} -gt 0 ] || paths=(src samples)
merged="$OUT_DIR/devskim.sarif"
first=1
for p in "${paths[@]}"; do
  out="$OUT_DIR/devskim-$(echo "$p" | tr '/' '_').sarif"
  dotnet devskim analyze -I "$p" -O "$out" -f sarif -d -g "**/bin/**,**/obj/**" --base-path . -x Error >/dev/null 2>&1 \
    || { echo "[devskim] devskim failed on $p" >&2; exit 3; }
  if [ "$first" -eq 1 ]; then cp "$out" "$merged"; first=0
  else python3 - "$merged" "$out" <<'PY'
import json, sys
a = json.load(open(sys.argv[1], encoding="utf-8-sig")); b = json.load(open(sys.argv[2], encoding="utf-8-sig"))
a["runs"][0]["results"].extend(b["runs"][0]["results"])
json.dump(a, open(sys.argv[1], "w", encoding="utf-8"))
PY
  fi
done

code=0
python3 "$QUALITY_DIR/devskim_check.py" "$merged" "$QUALITY_DIR/devskim-allowed.json" | summary || code=${PIPESTATUS[0]}
[ "$code" -eq 0 ] || fail "new security finding(s) (see above). Fix the code; an allow-list entry needs a reviewed reason."
say "passed"
