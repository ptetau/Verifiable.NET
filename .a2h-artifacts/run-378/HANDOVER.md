# Handover: delivery run #378 (27 Dec 2026, 08:45 UTC)

Read this first, then tracker issue #378 (the owner's decisions and the state of each issue), then `docs/decisions/`.

## Where things stand

- `main` is green at d89f2bd (#461).
- No agent is running, and this run has no timed check left.
- No question to the owner is open.
- Nine root issues are open, in this order: #366, #394, #363, #364, #368, #367, #362, #328, #365. #291 needs the owner: turn on secret scanning.

## Do next, in this order

1. **#462, tests only (mutation testing).** CI was green (33 passed, 2 skipped) at c42fb8f. It is one commit behind `main`, and its review was stopped with no verdict. Bring it up to date, get a new review, then merge. The review must apply some of the breaks and see the tests go red. It must also try to show that the 8 "harmless" breaks matter.
2. **#463, the last code slice of #366.** A type that grows as it nests no longer crashes the compiler. The work is pushed but unfinished; the PR body lists what is left. It changes verdicts, so the coordinator also reads the diff.
3. **#366, docs (S8).** Not started. Bring these to the state after #459, #460 and #461: `docs/reference/diagnostics.md#ver010`, `docs/trusted-core.md`, `llms.txt`, the guides and the `AGENTS.md` line. Write a migration note from a positional record with a rule to the checked form, including what replaces `with`. In `docs/decisions/0002`, explanation part only, "about 250 reports, 6 are real" becomes 448 reports on 246 lines, 7 real. Then close #366.
4. **The boundary rule** (#364, decision 0002): `plan-boundary.md`. B2 is done (#460). Left: B1, B3, B4, B5, B6, B7, B9, and B8 last. Measure the false alarms of B3 before asking the owner how strict it should be (question 1 in the plan). Question 2 is answered: the checks follow a verified library into every project that uses it (B9). Measure build time again on an idle machine; the limit is 10%.
5. **Five list fixes in one PR** (owner's words, on #378). `lists-inventory.md` has the details.
6. **#394**, then the order above. #438 (first slice of #368) is a paused draft.
7. **Second batch of mutation tests**: `mutation-survivors.md`. Start with `CheckedCodeRules`, `RuledShape` and `ContractMetadataGenerator.Checked`.

## Rules the owner set

- The coordinator writes no product code. Sonnet 5.6 agents build and review. At most two agents run at once, reviewers included. Never use extra usage.
- One slice is one PR on one topic, with a failing test first. The reviewer is a different agent, and is read-only.
- The coordinator may squash-merge when all of these hold: every check is green (33 passed, 2 skipped), the branch is not behind `main`, the review approves with no blocker, and each "Done when" line has a test that fails without the change. For a change of verdicts, the coordinator also reads the diff.
- Never merge on a red or pending check, force-push `main`, publish a release, loosen a test, add a suppression, or change gate configuration. The label `quality-gate-change` is the owner's.
- If `main` goes red after a merge, stop merging and revert through a normal PR.
- Only the owner changes a "Decision" section in `docs/decisions/`, in explicit words. Check the register before a slice and in each review.
- An issue names a root problem. A new bug goes on its root issue as a case with a repro.
- Samples may build at most 10% slower in total.
- Do not start "pass 2" (escalation) until the owner says so.

## Known limits and open cases

- #362: a record converted to an interface it implements can give `VER103`. It refuses good code; it is no false proof.
- #363: what a port still loses with no message is listed there.
- #461: another assembly can derive from a library's public record union through its `protected` copy constructor. No false proof was found.
- Removal candidates from #462: `TypeShapeModel.IsNonDefault` (never read) and the unknown-base clause at `ConstructionSets.cs:77`.

## What we learned

- Decide by types and closed lists, not by reading what a body of code does. The second way did not converge in #459 or #460.
- Compile every fix that a message suggests, in a test.
- Ask a reviewer to break the code and see the test go red. Reading alone missed blockers several times.
- Do not poll CI. Use one timed check, and unsubscribe from the activity of a new PR.

## Working on this machine

- Give each agent its own worktree. It needs a real copy of `external/GalaxyCheck`; the command is in `implementer-brief.md`.
- `dn.sh <command>` queues heavy builds: two at a time, each with 5 GB of memory free. Run the Analyzers tests in parts, since one full run can be killed for memory.
- Never run `git stash` (worktrees share it) or `dotnet build-server shutdown`.
- `semgrep` is not installed here; CI runs it.
- The fingerprint baseline and the scratch folders named in the briefs and plans were on the old machine. Make them again if you need them.

## Files here

| File | What it is |
|---|---|
| `implementer-brief.md`, `review-brief.md` | The common part of each agent's instructions |
| `plan-boundary.md` | The plan for the boundary rule, slices B1 to B9 |
| `lists-inventory.md` | Hand-kept lists in the code, and what goes wrong when an entry is missing |
| `mutation-survivors.md` | Breaks that no test noticed |
| `dn.sh` | The build queue |
| `../20261226-1100-risk-review-458.html` | The risk review of #458 |
