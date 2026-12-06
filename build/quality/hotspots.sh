#!/usr/bin/env bash
# Report: hotspots (churn x size) and change coupling, from git history with Code Maat. Advisory: it never fails.
# Writes artifacts/quality/hotspots.md (also to the job summary). On a PR, a changed file that is a top-10 hotspot gets
# a notice annotation that names the files that usually change with it.
# Needs the full history (fetch-depth: 0) and Java. History is read from HEAD only, so the same commit gives the same
# report. Ownership is shown as a share, without names.
source "$(dirname "${BASH_SOURCE[0]}")/lib.sh"
cd "$REPO_ROOT"

CODE_MAAT_VERSION=1.0.4
CODE_MAAT_SHA256=4287ae2034901844450f769547bc4497a0da1a6d1c7fa6fadc858705e6743b5f
JAR="$REPO_ROOT/.tools/code-maat/code-maat-$CODE_MAAT_VERSION-standalone.jar"
URL="https://github.com/adamtornhill/code-maat/releases/download/v$CODE_MAAT_VERSION/code-maat-$CODE_MAAT_VERSION-standalone.jar"

warn() { echo "[hotspots] WARNING: $*" >&2; echo "::warning::hotspots: $*" >&2; exit 0; }
command -v java >/dev/null 2>&1 || warn "java is not installed; no hotspot report"
command -v python3 >/dev/null 2>&1 || warn "python3 is not installed; no hotspot report"
[ "$(git rev-parse --is-shallow-repository)" = "false" ] || warn "shallow clone; check out with fetch-depth: 0"

if [ ! -f "$JAR" ] || ! echo "$CODE_MAAT_SHA256  $JAR" | sha256sum -c --quiet - 2>/dev/null; then
  mkdir -p "$(dirname "$JAR")"
  curl -fsSL "$URL" -o "$JAR.tmp" || warn "could not download Code Maat"
  echo "$CODE_MAAT_SHA256  $JAR.tmp" | sha256sum -c --quiet - || { rm -f "$JAR.tmp"; warn "Code Maat checksum mismatch"; }
  mv "$JAR.tmp" "$JAR"
fi

WORK="$OUT_DIR/hotspots"; rm -rf "$WORK"; mkdir -p "$WORK"
git log HEAD --numstat --date=short --no-renames --pretty=format:'--%h--%ad--%aN' -- src tests samples > "$WORK/git.log"
for a in revisions coupling main-dev; do
  java -jar "$JAR" -l "$WORK/git.log" -c git2 -a "$a" > "$WORK/$a.csv" 2>"$WORK/$a.err" || warn "Code Maat $a failed"
done
git ls-files -z -- 'src/*.cs' 'tests/*.cs' 'samples/*.cs' | xargs -0 wc -l | grep -v ' total$' | awk '{print $2","$1}' > "$WORK/size.csv"

rm -f "$OUT_DIR/hotspots.md"
QUALITY_CHANGED="$(changed_files 2>/dev/null || true)" python3 - "$WORK" "$OUT_DIR/hotspots.md" <<'PY' || true
import csv, os, sys
work, out = sys.argv[1], sys.argv[2]
def rows(name):
    with open(os.path.join(work, name), encoding="utf-8") as f:
        return list(csv.DictReader(f))
size = {}
with open(os.path.join(work, "size.csv"), encoding="utf-8") as f:
    for line in f:
        path, n = line.rstrip("\n").rsplit(",", 1)
        size[path] = int(n)
revs = {r["entity"]: int(r["n-revs"]) for r in rows("revisions.csv")}
owner = {r["entity"]: (int(r["added"]), int(r["total-added"])) for r in rows("main-dev.csv")}  # names are not used
coupling = [(r["entity"], r["coupled"], int(r["degree"]), int(r["average-revs"])) for r in rows("coupling.csv")]

hot = sorted(((revs[p] * size[p], revs[p], size[p], p) for p in revs if p in size and p.endswith(".cs")), key=lambda t: (-t[0], t[3]))
top = hot[:20]
coupled = {}
for a, b, deg, avg in coupling:
    if a.endswith(".cs") and b.endswith(".cs") and deg >= 50 and avg >= 5:
        coupled.setdefault(a, []).append((deg, b)); coupled.setdefault(b, []).append((deg, a))
for k in coupled:
    coupled[k].sort(key=lambda t: (-t[0], t[1]))

lines = ["### Hotspots (advisory)", "",
         "Score = commits touching the file x its line count, over the whole history. Change coupling: files that changed",
         "together in at least half of their commits (5 or more commits on average).", "",
         "| # | File | Commits | Lines | Score | Main author's share of added lines | Usually changes with |",
         "| --- | --- | --- | --- | --- | --- | --- |"]
for i, (score, n, loc, p) in enumerate(top, 1):
    share = ""
    if p in owner and owner[p][1]:
        share = f"{100 * owner[p][0] // owner[p][1]}%"
    co = ", ".join(f"`{os.path.basename(b)}` ({d}%)" for d, b in coupled.get(p, [])[:3])
    lines.append(f"| {i} | `{p}` | {n} | {loc} | {score} | {share} | {co} |")
lines += ["", "#### Strongest change coupling", "", "| File | Coupled file | Degree | Avg commits |", "| --- | --- | --- | --- |"]
strong = sorted(((d, a, b, avg) for a, b, d, avg in coupling if a.endswith(".cs") and b.endswith(".cs") and avg >= 5), key=lambda t: (-t[0], t[1], t[2]))[:15]
for d, a, b, avg in strong:
    lines.append(f"| `{a}` | `{b}` | {d}% | {avg} |")
with open(out, "w", encoding="utf-8") as f:
    f.write("\n".join(lines) + "\n")

changed = set(filter(None, os.environ.get("QUALITY_CHANGED", "").split("\n")))
for rank, (_, n, loc, p) in enumerate(top[:10], 1):
    if p in changed:
        co = ", ".join(b for _, b in coupled.get(p, [])[:5]) or "no strongly coupled file"
        print(f"::notice file={p},title=Hotspot #{rank}::This file is hotspot #{rank} ({n} commits, {loc} lines). "
              f"Review it closely; files that usually change with it: {co}.", file=sys.stderr)
PY
[ -f "$OUT_DIR/hotspots.md" ] || warn "the report could not be built (see the error above)"
summary < "$OUT_DIR/hotspots.md"
say "report written to $OUT_DIR/hotspots.md"
