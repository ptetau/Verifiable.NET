---
name: refactor-hotspot
description: >
  Takes the worst code quality hotspot of this repository and repairs it with no change of
  behaviour. Picks the file with the highest priority in the code map (structural debt x churn),
  plans a few stages of Extract Method, writes exact work cards, has a small model apply the
  cards and a stronger model review them, and proves each stage with the proof-script
  fingerprint, the tests and the codescore gate. Delivers one pull request for each stage. Use
  when the user says "/refactor-hotspot", or asks to fix the next hotspot, the worst file, or
  the most complex methods. Also use to continue a hotspot refactor that is in progress.
---

# Refactor hotspot

## Goal

The methods that hold most of the structural debt of one hotspot file are under the limits of
the codescore gate, or much nearer to them. The behaviour of the code is the same: each proof
script is byte-identical, and no test changed.

## Inputs

- An optional file path. With no path, the next hotspot:
  `build/quality/codemap.sh`, then
  `python3 .claude/skills/refactor-hotspot/scripts/next_hotspot.py artifacts/quality/codemap.json --skip FILE`.
  Skip each file that has a merged or open pull request with the title `<File> refactor, stage N`.
- `references/card-rules.md`: the rules that each work card obeys.
- `references/review-prompt.md`: the prompt for the reviewer.
- `scripts/fingerprint.sh OUT_DIR`: the proof-script fingerprint and the outcome of each test.
- `scripts/audit.py OLD NEW`: the added lines of a file that are not moved lines.
- `scripts/move_methods.py` and `scripts/verify_move.py`: the move of the last stage, and its check.

## Outputs

- A plan page for approval (`/a2h-plan`), on the first run for a file: the methods in scope, the
  stages, and the two choices (delivery, and a last stage that moves methods to partial files).
- For each stage, one pull request with the title `<File> refactor, stage N: <topic>`. Its body
  gives the codescore table, the debt of the file before and after, and the result of each gate.
- When the last stage is merged: the numbers before and after, and the next hotspot.

## Steps

1. **Pick and plan.** Read each method in scope in full. Group the methods into 2 to 4 stages by
   topic, each one commit. Stop for approval of the plan page. Ask in the same turn who merges.
2. **Baseline (one time).** Build `main` as CI does. Run `fingerprint.sh` on it. For a file that
   cannot change a proof script (for example in `src/Verifiable.Query`), the baseline is the
   test outcomes and the byte-identical JSON output of the command the code serves.
3. **Cards.** For each stage, write one card for each extraction: the block (the text of its
   first and last line), the name, the full signature, the call that replaces the block, and
   the summary line. Design the cards yourself; the implementer does not choose.
   - A new method has at most 7 parameters, cognitive complexity 15, nesting 4 and NPath 200.
     Seven `if` statements in a row reach the NPath limit, so split a long chain into two
     methods. Do not join the calls with `||`: more than three operators in one condition is a
     finding of the count ratchet (S1067).
   - Shape the code so that the count ratchet finds nothing new. No `!` on a parameter that
     cannot be null (S8969). No `else` after a branch that ends in `return`, `throw` or
     `continue` (MA0071). No `if` whose only statement is another `if` (S1066): put the whole
     `if`, with its condition, in the `TryX` method.
   - When a new method needs more than 7 values, bundle the ones that travel together in one
     private record (a site, a frame), and unpack them into locals with the old names.
   - A block that returns from the outer method becomes `bool TryX(..., out T result)`.
   - A block that writes a local that is read later returns it (a tuple for two).
   - A value that a pure getter gives (`inv.TargetMethod`) can be read again in the new method,
     only where the outer variable was not assigned before that point.
   - The order of the calls is behaviour. Never move a block across a call that lowers code.
4. **Implement.** Give the cards and `card-rules.md` to a Haiku agent, in a separate git
   worktree, with a script that builds only the project of the file. It does not commit.
5. **Gates.** Run all of them on the result. Each must pass before the review.
   - `audit.py`: each added line is a signature, a summary, a call site or a `return` line.
   - `codescore gate --base origin/main`: no `over limit` line, and each touched method `better`.
   - `build/quality/format.sh`, and the build with no warning.
   - `build/quality/ratchet.sh` in the worktree: no rule went up. Run it before the review; CI
     runs it too, but a failure there costs a CI round and a second review.
   - `git diff --stat origin/main -- tests/ build/` is empty.
   - A new method over a limit gets one follow-up card. A card that fails two times is
     rewritten or dropped; the method then stays as it was.
6. **Review.** Give `review-prompt.md`, the two versions of the file, the diff, the cards and the
   audit to a Sonnet agent at extra-high effort. It does not see the report of the implementer,
   and it does not edit. A blocker goes back to the implementer as a card.
7. **Fingerprint.** Build the solution in the worktree and run `fingerprint.sh` there (a
   worktree needs a real copy of `external/GalaxyCheck` without `bin` and `obj`; a link breaks
   the build). `diff` of the two `tests.txt` files must be empty. Some tests have random content,
   so measure the noise one time: run `fingerprint.sh` two times on the same binaries and count
   the lines of `diff` of the two `scripts.txt` files (76 lines of 67,564 in December 2026). A
   stage passes when its difference from the baseline is no larger than that noise. A larger
   difference means an order changed: find the card and undo it.
8. **Deliver.** Commit, push, open the pull request, and watch CI. Merge only with the authority
   the user gave in step 1. Start the next stage from the new `main`. While CI runs, the next
   stage can go through steps 3 to 7 in its own worktree, on top of this one.
9. **Last stage (optional): move.** `scripts/move_methods.py MAIN NEW FIRST STOP SUMMARY` moves
   one run of whole members to a new partial file, byte for byte. `scripts/verify_move.py BEFORE
   AFTER NEW...` must print `lines lost: 0 lines added: 0`. Keep a line that a gate allow-list
   names by file (`build/quality/devskim-allowed.json`) in its file. Then run
   `ratchet.sh --update` to lower the baseline.

## Constraints

- Extract Method only, until the optional last stage, which only moves whole methods to
  partial files. No new type that is not private, no rewritten expression, no changed message.
- Do not change a file under `tests/` or `build/quality/`, except `baseline.json` in the last
  stage (`ratchet.sh --update`, lower counts only), which needs the label `quality-gate-change`.
- Do not split a method only to lower a number. Each new method names a real step, and the
  comments that are in the code today usually give the name.
- Never weaken a gate to let a card pass.
- The planner writes no product code, the implementer chooses no design, and the reviewer edits
  nothing.
- One hotspot file at a time for each session. Two runs on files of the same partial class
  conflict.

## Done when

- Each stage is merged, and CI was green on each.
- `codemap.sh` shows lower debt for the file after each stage, and no method in it is worse.
- The reply gives the debt and the worst cognitive complexity before and after, and names the
  next hotspot from `next_hotspot.py`.
