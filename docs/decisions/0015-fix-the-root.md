# 0015: Issues name a root problem, and a fix closes the category

## Decision

Owner, 22 December 2026:

> Let's make a rule that all issues target the root problem and the ac is a categorical fix.

"AC" is the acceptance criteria: what must be true before the issue is closed.

*Only the section above binds. The rest of this page is an explanation, written by an agent.*

## What this means

- An issue names a root problem, not one symptom.
- Its "Done when" lines close the whole category. That includes a test that fails when a new member of the category appears and nobody handled it.
- A new bug goes on the issue of its root, as a case with steps to repeat it. It gets its own issue only when no root fits.

## Why

Bug by bug, the same mistake came back in a new shape. A list of dangerous cases never ends. A rule that says what is safe, and refuses the rest, does end.

## Example

One review found that writing `ref (_v)` hid a change that writing `ref _v` did not. Adding the brackets to a list would fix that one case, and the next review would find another. The better fix was one rule that made most of the list unnecessary.

## What it rules out

- Closing an issue because the reported example works.
- A fix that adds one more special case when a rule would cover the kind.
- Lists kept by hand with no test that notices a missing entry.

## What we turned down

- **One issue per bug.** The count looks better, but it hides that the bugs are the same bug.

## What it costs

Issues stay open longer, and the count falls slowly even while work is merged.

## Status

Applies to all issues and pull requests in this repository.
