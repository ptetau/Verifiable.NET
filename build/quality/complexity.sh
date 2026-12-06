#!/usr/bin/env bash
# Gate: no method's estimated Big-O got worse. For each src/ project with a changed .cs file, ComplexityAnalysis.Tool
# snapshots the project at the merge base with main and at HEAD, and compares them. Fails on a proven regression
# (for example O(n) -> O(n^2) in the same method). Estimates the tool cannot order (Unknown, or O(n) vs O(n*m)) do not
# fail. The baseline is rebuilt from the merge base every run, so no snapshot is committed.
# It also fails when a method that was already above cognitive complexity 15 (S3776) got more complex: the S3776 count
# in the ratchet cannot see one long method growing. Cognitive complexity is known for every method; Big-O was known
# for only about 4% of methods when the gate started (the tool returns Unknown for Roslyn and immutable-collection calls).
# Usage:
#   complexity.sh                 compare the changed src/ projects with the merge base
#   complexity.sh --rank <proj>   print the 20 most complex methods of a project, worst first (for agents)
#   complexity.sh --canary <name> compare canaries/<name>/before with canaries/<name>/after (the self-test)
source "$(dirname "${BASH_SOURCE[0]}")/lib.sh"
ensure_dotnet_tools
require_tool python3 "your OS package manager"
cd "$REPO_ROOT"

WORK="$OUT_DIR/complexity"; rm -rf "$WORK"; mkdir -p "$WORK/base" "$WORK/head" "$WORK/compare"
regressions=0
COGNITIVE_LIMIT=15

# Source trees go in a temp directory: the tool skips files under a directory named `artifacts` (build output).
TREES="$(mktemp -d)"
cleanup() {
  [ -d "$TREES/base" ] && git -C "$REPO_ROOT" worktree remove --force "$TREES/base" >/dev/null 2>&1 || true
  rm -rf "$TREES"
}
trap cleanup EXIT

snapshot() { # snapshot <project> <out.json>
  dotnet complexity-analysis analyze "$1" --format json --snapshot --output "$2" >"$2.log" 2>&1 \
    || { tail -20 "$2.log" >&2; echo "[complexity] analysis of $1 failed" >&2; exit 3; }
  # A snapshot with no file would make every comparison pass; treat it as a tool failure.
  python3 -c "import json,sys; sys.exit(0 if any(p['Files'] for p in json.load(open(sys.argv[1]))['Projects']) else 1)" "$2" \
    || { echo "[complexity] the snapshot of $1 holds no source file" >&2; exit 3; }
}

compare() { # compare <name> <base.json> <head.json>
  local code=0
  dotnet complexity-analysis compare "$2" "$3" --format json --output "$WORK/compare/$1.json" --fail-on-regression \
    >/dev/null 2>"$WORK/compare/$1.err" || code=$?
  case "$code" in
    0) ;;
    2) regressions=$((regressions + 1)) ;;
    *) cat "$WORK/compare/$1.err" >&2; echo "[complexity] compare failed for $1 (exit $code)" >&2; exit 3 ;;
  esac
  python3 "$QUALITY_DIR/complexity_compare.py" growth "$2" "$3" "$COGNITIVE_LIMIT" > "$WORK/compare/$1.growth" \
    || regressions=$((regressions + 1))
}

if [ "${1:-}" = "--rank" ]; then
  proj="${2:-}"; [ -f "$proj" ] || { echo "--rank needs a .csproj path" >&2; exit 3; }
  snapshot "$proj" "$WORK/head/rank.json"
  python3 "$QUALITY_DIR/complexity_compare.py" rank "$WORK/head/rank.json" 20
  exit 0
elif [ "${1:-}" = "--canary" ]; then
  name="${2:-complexity}"; tmp="$TREES/canary"; mkdir -p "$tmp"
  cp "$CANARY_DIR/$name/before/"* "$tmp/"; snapshot "$tmp/Canary.csproj" "$WORK/base/Canary.json"
  cp "$CANARY_DIR/$name/after/"* "$tmp/";  snapshot "$tmp/Canary.csproj" "$WORK/head/Canary.json"
  compare Canary "$WORK/base/Canary.json" "$WORK/head/Canary.json"
else
  projects="$(changed_files | grep -E '^src/[^/]+/.*\.cs$' | cut -d/ -f2 | sort -u || true)"
  if [ -z "$projects" ]; then
    say "no src/ C# file changed; nothing to compare"; exit 0
  fi
  mb="$(merge_base)"; [ -n "$mb" ] || { say "no merge base with main; nothing to compare"; exit 0; }
  BASE_TREE="$TREES/base"
  git worktree add -q --detach "$BASE_TREE" "$mb"
  # The submodule is not checked out in a new worktree; share this checkout's copy.
  [ -e "$BASE_TREE/external/GalaxyCheck/src" ] || { rmdir "$BASE_TREE/external/GalaxyCheck" 2>/dev/null || true; ln -s "$REPO_ROOT/external/GalaxyCheck" "$BASE_TREE/external/GalaxyCheck"; }
  for p in $projects; do
    proj="src/$p/$p.csproj"
    [ -f "$proj" ] || continue
    say "comparing $p with $(git rev-parse --short "$mb")"
    dotnet restore "$proj" >/dev/null 2>&1 || true
    snapshot "$proj" "$WORK/head/$p.json"
    if [ -f "$BASE_TREE/$proj" ]; then
      dotnet restore "$BASE_TREE/$proj" >/dev/null 2>&1 || true
      snapshot "$BASE_TREE/$proj" "$WORK/base/$p.json"
      compare "$p" "$WORK/base/$p.json" "$WORK/head/$p.json"
    fi
  done
fi

python3 - "$WORK/compare" <<'PY' | summary
import json, os, sys
d = sys.argv[1]
rows = []
for name in sorted(os.listdir(d)):
    if name.endswith(".json"):
        for f in json.load(open(os.path.join(d, name), encoding="utf-8")).get("Findings", []):
            if f.get("Classification") == "regression":
                loc = f.get("Location") or {}
                rows.append((name[:-5], f["StableId"], f.get("Before"), f.get("After"), loc.get("StartLine", "?")))
print("### Complexity (Big-O estimates)\n")
if not rows:
    print("No method's estimated complexity got worse.")
for proj, member, before, after, line in rows:
    print(f"- {proj}: `{member}` (line {line}) went from {before} to {after}")
growth = [l for n in sorted(os.listdir(d)) if n.endswith(".growth") for l in open(os.path.join(d, n), encoding="utf-8")]
if growth:
    print("\nMethods above the cognitive-complexity limit that grew:\n")
    print("".join(growth), end="")
PY
[ "$regressions" -eq 0 ] || fail "complexity got worse (see above). Use a better algorithm, or split the method instead of growing it."
say "passed"
