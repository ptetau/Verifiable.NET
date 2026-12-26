# 0007: Verified code may not make a `default` of a wrapper type

## Decision

The owner's answer of 20 December 2026, recorded on the tracker [#378](https://github.com/ptetau/Verifiable.NET/issues/378): refuse every `default` of a `[TypeAlias<T>]` or `[Refined<T>]` struct in checked code, with `VER008`. The struct gets no extra "was constructed" field.

*Only the section above binds. The rest of this page is an explanation, written by an agent.*

## Why

C# can always make an empty struct, and no constructor runs for it. For a wrapper such as `AccountId`, whose rule is "an id is positive", the empty value holds 0 and breaks the rule.

## Example

```csharp
[TypeAlias<int>("An id is positive.")]
public readonly partial record struct AccountId
{
    public static bool IsValid(int value) => value > 0;
}
```

In verified code, `AccountId id = default;` is an error. Write `AccountId.From(1)`, or use `AccountId?` when there may be no id.

## What it rules out

- `default`, `default(T)` and `new T()` of such a type in verified code. It is refused also where the rule happens to allow the empty value, so that nobody has to work out which types are exceptions.

## What we turned down

- **A hidden "was constructed" field**, checked at entry. It makes every such struct larger, and changes its memory layout.

## What it costs

A few places need a nullable value or a real first value.

## Status

Built for verified code, in every build. Unproved code is covered only when the boundary rule is on ([0002](0002-hard-boundary.md)).
