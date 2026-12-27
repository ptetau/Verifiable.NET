# Implementer brief (common part) — delivery run, tracker issue #378

You implement ONE slice (one PR) in `ptetau/Verifiable.NET`. Your slice-specific part names the issue, the scope,
the files you may touch, the tier and the branch. Read first: `AGENTS.md`, `build/quality/README.md`, the issue
(`gh api repos/ptetau/Verifiable.NET/issues/<N> --jq .body`), and the plan section "One slice, start to finish" of #378.

## Environment (already prepared; do not reinstall)
- .NET SDK 8, 9, 10, 11 on PATH. Z3 5.3.3 at `~/.verifiable/z3/z3` (auto-discovered).
- Do NOT export `VERIFIABLE_Z3_PATH` (it makes 21 tests fail that pin the "managed" location).
- Export `VERIFIABLE_AGENT=1 GALAXYCHECK_AGENT=1 DOTNET_CLI_TELEMETRY_OPTOUT=1`.
- `semgrep` is not installed locally (that gate reports tool missing; CI runs it). `rsync` is not installed.
- Only `gh api` (REST) works; `gh pr ...` and GraphQL are refused.
- The machine has 4 cores. A full solution build is ~5 min, the full test run ~22 min. Prefer project builds and
  filtered tests while iterating; run the full things once at the end.

## Worktree (do NOT work in /home/user/Verifiable.NET itself)
```
cd /home/user/Verifiable.NET && git fetch -q origin main
git worktree add /home/user/wt/<slice> -b <branch> origin/main
(cd external/GalaxyCheck && tar --exclude=bin --exclude=obj --exclude=.git -cf - .) | (cd /home/user/wt/<slice>/external/GalaxyCheck && tar -xf -)
```
(The worktree needs a real copy of `external/GalaxyCheck` without `bin`/`obj`; a link breaks the build. Never `git add` that folder: check `git status` before each commit and stage files by name.)

## Method
1. Write the failing test(s) first. Run them and KEEP the red output (test name + failure message) for the PR body.
2. Write the code. Smallest change that meets the issue. Stay inside the files named in your slice part.
3. Run, in the worktree: `build/quality/all.sh --fast`; the tests for the area; then the full suite once
   (`dotnet build Verifiable.NET.sln -c Release` then `dotnet test Verifiable.NET.sln -c Release --no-build`).
   Tier 1 only: after the full build, run `bash .claude/skills/refactor-hotspot/scripts/fingerprint.sh <out>` (it runs
   the full suite itself, so it replaces the plain `dotnet test`). Run it with GALAXYCHECK_AGENT=1 (fixed property seed; without it about 100 scripts differ by chance). Compare with the baseline of `main` 9a6b162 in
   `/tmp/claude-0/s/706829890863/scratchpad/fp/base-a/`: `diff tests.txt` must show only tests you added;
   `diff scripts.txt | wc -l` must be at most 78 (the measured noise of two runs on the same binaries) unless your
   slice part says otherwise. A slice that only adds tests may add scripts for the new tests: then explain every
   added script group in the PR.
4. Commit (message in the style of `git log`; end the message with these two lines exactly:
   `Co-Authored-By: <the line your session gives you for commits>` and
   `Claude-Session: <the link of your own session>`).
   Do not put any model name anywhere else. Push: `git push -u origin <branch>` (retry network errors up to 4 times).
   If the push is refused because of the branch name, stop and report that exact error; do not try other remotes.
5. Open a DRAFT pull request with `gh api -X POST repos/ptetau/Verifiable.NET/pulls -f title=... -f head=<branch> -f base=main -F draft=true -F body=@file`.
   Body, in the style of earlier PRs here (see `gh api repos/ptetau/Verifiable.NET/pulls/377 --jq .body`): `## Summary`,
   `## Done when` (a table: each "Done when"/fix line of the issue -> the test that covers it -> red output before,
   green after), `## Verdict changes` (every program whose verdict changes, or "None"), `## Checks` (result of each
   local gate, test counts, fingerprint numbers for tier 1), `## Notes`. Use "Closes #N" only if your slice part says
   this is the last slice of the issue; otherwise "Part of #N". End the body with:
   `🤖 Generated with [Claude Code](https://claude.com/claude-code)` then a blank line then
   the link of your own session.

## Hard rules
- Never change gate configuration: `build/quality/baseline.json`, anything in `build/quality/canaries/`, any allow-list
  (`devskim-allowed.json`, `.semgrepignore`, ...). Never add the label `quality-gate-change`.
- Never weaken or change the expectation of an existing test (unless the issue asks for exactly that change). No new
  `[Unverifiable]`, no skipped test, no `#pragma warning disable`, `[SuppressMessage]`, `<NoWarn>`, lowered severity.
- Tier 2: list every verdict change in the PR. The `AGENTS.md` kernel rule holds: a change that can alter a verdict in
  the trusted core goes in `src/Verifiable.Core` with a `Spec.Ensures` and a matching break in
  `KernelSelfVerificationTests`. Read `docs/trusted-core.md` to decide whether your change is in the trusted core.
- Do not merge. Do not touch `main`. Do not edit issue #378.
- If you find a real bug outside your scope, do not fix it: say so in your report with a repro.

## Park rules (from #378, word for word)
The implementer stops and parks the slice when any of these is true:
- The same failure survives two fix attempts (test, gate or CI).
- The reviewer rejects twice.
- The fix needs a gate configuration change, a changed test expectation, or a verdict change the issue does not list.
- The fix needs a design choice the issue does not settle.
- The work spreads to files outside the brief.
- It judges it cannot do the change safely.

To park: the PR stays a draft and gets the `parked` label. The implementer leaves a stuck note as a PR comment: the
goal, what it tried, the exact failing output, its best guess, and what it needs. The coordinator lists the slice under
"Parked slices" above, marks dependants `blocked`, and moves on.

(How: push what you have, open the draft PR if none exists, then
`gh api -X POST repos/ptetau/Verifiable.NET/issues/<pr>/labels -f 'labels[]=parked'` and post the stuck note with
`gh api -X POST repos/ptetau/Verifiable.NET/issues/<pr>/comments -F body=@file`. End that comment with a line `---`
and a line `_Generated by [Claude Code](https://claude.ai/code)_`.)

## Your report back (15 lines at most, plain text, nothing else)
PR link; branch and head commit; files touched; result of each local gate (all.sh --fast per gate, area tests, full
suite counts, fingerprint numbers if tier 1); verdict changes (or "none"); open risks; and `PARKED: <reason>` if you
stopped. Do not paste code.
- Never use git stash: the stash list is shared by all worktrees. Commit a work-in-progress commit, or copy files to the scratchpad.

## Decision register
Before you start, read `docs/decisions/README.md` (from #458) and the pages your slice touches. Only the "Decision" section of a page binds. If your work conflicts with one, stop and report. Never edit a Decision section.

**Required, first step (owner, 26 Dec: "check the decision records before embarking, and when reviewing"):** before any code, read the index and each page your slice touches. Put a section `## Decisions checked` in the PR body: each page number, one line on how the change fits its Decision section, and any page whose Status you updated. If one does not fit, stop and report before you write code.
