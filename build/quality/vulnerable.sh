#!/usr/bin/env bash
# Gate: no NuGet package with a published vulnerability, direct or transitive. Blocking.
# `dotnet list package --vulnerable` exits 0 even when it finds one, so this reads its JSON.
# Usage: vulnerable.sh [project-or-solution]   (default: Verifiable.NET.sln)
source "$(dirname "${BASH_SOURCE[0]}")/lib.sh"
require_tool dotnet "https://dot.net/v1/dotnet-install.sh, or the SDK installer"
require_tool python3 "your OS package manager"
cd "$REPO_ROOT"

target="${1:-Verifiable.NET.sln}"
dotnet restore "$target" >"$OUT_DIR/vulnerable-restore.log" 2>&1 \
  || { tail -20 "$OUT_DIR/vulnerable-restore.log" >&2; echo "[vulnerable] restore failed" >&2; exit 3; }
dotnet list "$target" package --vulnerable --include-transitive --format json > "$OUT_DIR/vulnerable.json" 2>"$OUT_DIR/vulnerable.err" \
  || { cat "$OUT_DIR/vulnerable.err" >&2; echo "[vulnerable] dotnet list package failed" >&2; exit 3; }

code=0
python3 - "$OUT_DIR/vulnerable.json" <<'PY' | summary || code=${PIPESTATUS[0]}
import json, sys
data = json.load(open(sys.argv[1], encoding="utf-8-sig"))
rows = set()
for p in data.get("projects", []):
    for fw in p.get("frameworks", []):
        for kind in ("topLevelPackages", "transitivePackages"):
            for pkg in fw.get(kind, []):
                for v in pkg.get("vulnerabilities", []):
                    rows.add((p["path"].split("/")[-1], pkg["id"], pkg.get("resolvedVersion", "?"), v.get("severity", "?"),
                              v.get("advisoryurl", ""), "direct" if kind == "topLevelPackages" else "transitive"))
print("### Vulnerable packages\n")
if not rows:
    print("No package with a known vulnerability.")
    sys.exit(0)
print("| Project | Package | Version | Severity | Kind | Advisory |\n| --- | --- | --- | --- | --- | --- |")
for r in sorted(rows):
    print(f"| {r[0]} | {r[1]} | {r[2]} | {r[3]} | {r[5]} | {r[4]} |")
sys.exit(1)
PY
[ "$code" -eq 0 ] || fail "vulnerable package(s) (see above). Upgrade the package, or pin a fixed version of the transitive one."
say "passed"
