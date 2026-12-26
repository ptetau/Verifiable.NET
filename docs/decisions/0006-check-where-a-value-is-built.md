# 0006: A rule is checked where a value is built

## Decision

Owner, 24 December 2026, after asking to "discuss proper fixes":

> Do #366 next, after #435 and #437

This chose to check a type's rule once, when the value is built, instead of turning on the run-time check at every entry to proved code. So:

- The construction check always runs, in every build.
- The entry check (`VerifiableRuntimeBoundaryChecks`) stays **optional and off by default**.
- The entry check does not look again at what the construction check already read.

One detail follows from [0002](0002-hard-boundary.md), decided on 26 December 2026: the construction check **does not go through the items of a collection**. The compiler refuses unproved code that makes an empty or `null` item, and the optional entry check still looks at each one.

## Why

If an invalid value can be built, every door into proved code has to look for it, at every depth, on every call. One missed door is a false proof. If an invalid value cannot be built, there is nothing to look for.

It is also cheaper. A value is built once and used many times.

## Example

`LedgerState` holds a list of journal entries. Building one checks that the list is there and that the ledger's own rule holds. It does not go through the list.

If it did, posting would get slower as the journal grows. Each posting makes a new state, so adding 10,000 entries one at a time would check about 50 million items.

## What it rules out

- Turning the entry check on by default as a way to fix a gap in construction.
- A construction check whose cost grows with the size of a collection.
- Two checks of the same fact, one after the other.

## What we turned down

- **The entry check on by default.** It treats the symptom, and costs time on every call.
- **Checking all items on every build of a value.** Safe, but too slow for a ledger.

## What it costs

Types with a rule must be written so that no route skips the check ([0004](0004-no-hidden-change-to-user-code.md), [0005](0005-only-members-a-rule-reads.md)). Until 0002 is built, a project with default settings does not catch an empty item that unproved code puts in a list.

## Status

Partly built. The construction check exists and runs in every build, for types that call it. The entry check still looks at everything. Making it skip what was already checked is part of [#366](https://github.com/ptetau/Verifiable.NET/issues/366).
