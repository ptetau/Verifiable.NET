# 0009: Nothing is trusted because it looks harmless

## Decision

Owner, 21 December 2026:

> it doesn't sound ok that we blindly trust that ToString Equals and GetHashCode are blindly trusted

So code counts as checked only when there is evidence:

- it was proved here;
- it was proved elsewhere by the same version ([0008](0008-same-version-libraries.md));
- it is a .NET member on the reviewed list, with a run-time test behind it;
- it is code that our tool generates, with a run-time test of what it claims;
- or somebody marked it as trusted by hand, in the source, where a reader can see it (`[PureAxiom]`).

Everything else is not trusted, and that is the default answer.

## Why

Every record has a `ToString`, `Equals` and `GetHashCode` that the compiler writes. They look harmless, so they were listed as checked. But they call the same methods on each part, and a part can hold code that throws.

"It is surely fine" is how false proofs get in. A list of what is dangerous always misses something. A list of what is safe fails in the right direction.

## Example

`record Order(int Id, string Name)` has a `ToString` that the compiler wrote. It calls `int.ToString()`, which is not on the reviewed list. So another assembly may not call `order.ToString()` in proved code. It may compare two orders, because the equality of `int` and `string` is on the list, with tests.

## What it rules out

- Trust by name, by namespace, or because "the compiler wrote it".
- A new entry on the list of .NET members with no run-time test.
- A default answer of "trusted" for something the tool does not recognise.

## What we turned down

- **Trusting compiler-written members as a group.** It was the behaviour before, and it was wrong.

## What it costs

Some harmless calls are refused until somebody adds the member with a test.

## Status

Partly built. Compiler-written members follow this. Some other paths still trust .NET code that is not on the list, and some generated code has no run-time test. Both are listed on [#363](https://github.com/ptetau/Verifiable.NET/issues/363).
