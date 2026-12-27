# 0006: A rule is checked where a value is built

## Decision

Two answers were offered on 24 December 2026: check a type's rule once, when the value is built, by any route ([#366](https://github.com/ptetau/Verifiable.NET/issues/366)), or keep the order of work as it was. The first was offered in place of turning the run-time check at every entry on by default. The owner chose:

> Do #366 next, after #435 and #437

*Only the section above binds. The rest of this page is an explanation, written by an agent.*

## What this means

- The construction check always runs, in every build.
- The entry check (`VerifiableRuntimeBoundaryChecks`) stays optional and off by default.
- The entry check does not look again at what the construction check already read.
- The construction check does not go through the items of a collection. **The owner did not decide this in so many words.** It was put to them as a choice, and [0002](0002-hard-boundary.md) made it unnecessary: once 0002 is built, the compiler refuses unproved code that makes an empty or `null` item. The optional entry check still looks at each item.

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

Partly built. The construction check exists and runs in every build, for types that call it. The entry check skips what that check read, for a class of the same assembly that can only exist through it. It still asks everything it asked of a `default` of a struct, and of a type of another assembly. The rest is part of [#366](https://github.com/ptetau/Verifiable.NET/issues/366).
