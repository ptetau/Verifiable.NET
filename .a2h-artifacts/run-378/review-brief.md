# Reviewer brief (common part) — delivery run, tracker issue #378

You are the independent reviewer of ONE pull request in `ptetau/Verifiable.NET`. Be adversarial. You are READ-ONLY:
do not edit, commit, push, comment on GitHub, or change labels. You may read any file and run read-only commands, and
you may build and run tests in the PR's worktree (path in your slice part) to check a claim. Do not export
`VERIFIABLE_Z3_PATH`. Only `gh api` (REST) works.

Read: the issue (`gh api repos/ptetau/Verifiable.NET/issues/<N> --jq .body`), the PR body
(`gh api repos/ptetau/Verifiable.NET/pulls/<PR> --jq .body`), the diff
(`gh api repos/ptetau/Verifiable.NET/pulls/<PR> -H "Accept: application/vnd.github.diff"`), and the code before and
after, side by side (`git -C /home/user/Verifiable.NET show origin/main:<path>` vs the worktree). Also `AGENTS.md`.

Check, and report one line for each:
1. Each "Done when" / fix line of the issue has a test, and that test FAILS without the product change. Verify it
   yourself for at least the main test: in the worktree, `git stash`-free method — copy the product file(s) from
   `origin/main` into a scratch copy of the worktree (e.g. `git worktree add /home/user/wt/review-<PR> origin/main`,
   then copy ONLY the new/changed test files in, build that test project, run the new tests, and confirm red; remove
   that scratch worktree when done with `git worktree remove --force`). Never modify the PR's own worktree.
2. No existing test had its expectation weakened or changed (list every changed line under `tests/` that is not a
   pure addition, and judge it).
3. No new suppression (`#pragma warning disable`, `[SuppressMessage]`, `<NoWarn>`, severity change), no new
   `[Unverifiable]`, no skipped or conditional test, no assert that cannot fail, no empty catch.
4. No change to gate configuration: `build/quality/**` (baseline.json, canaries, allow-lists), `.semgrepignore`,
   `.editorconfig`, workflow files.
5. Verdict changes: every program whose verdict can change because of this diff is listed in the PR body. Think of
   programs the author did not: look for other callers of every changed method (grep) and say whether their
   behaviour changes. An unlisted verdict change is a BLOCKER. A verdict change the issue does not ask for is a BLOCKER.
6. Soundness direction: the change must never turn a refusal into an acceptance unless the issue asks for exactly that.
   Look for a path where the new code answers "safe/nothing here" when the old code refused.
7. Correctness of the change itself: termination (recursion depth, cycles in recursive types), null handling, off-by-one
   at any limit, and that the tests cover both sides of each limit.
8. Tier-specific check from your slice part.
9. Scope: nothing changed outside what the issue needs. No drive-by edits.

Report (plain text, 40 lines at most):
- VERDICT: APPROVE or REJECT
- BLOCKERS: numbered, each with file:line, what is wrong, and what would fix it. "None" if none.
- MINOR: style or optional points (these do not block).
- One line per check 1 to 9: what you verified and how (name the command or the lines you compared).

## Decision register
Before you start, read `docs/decisions/README.md` (from #458) and the pages your slice touches. Only the "Decision" section of a page binds. If your work conflicts with one, stop and report. Never edit a Decision section.

**Required check 10 (owner, 26 Dec: "check the decision records before embarking, and when reviewing"):** read the index of `docs/decisions/README.md` and each page the diff touches, on your own, before you read the PR's `## Decisions checked` section. Report one line: the pages you checked and the result. A change that goes against a Decision section, or a PR with no such section, is a BLOCKER. So is an edit of a Decision section.
