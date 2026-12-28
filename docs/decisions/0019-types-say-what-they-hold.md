# 0019: In verified code, a type says what it holds

## Decision

Owner, 28 December 2026:

> Can we disallow vanilla object inside verifiable code?

> I agree with the generic restrictions too

> can we just reject implementations that do not have proofs?

> we only guarantee the provable behavior of verifiable.NET code if the consumer of our code is also using verifiable.NET.

The same day, asked "Settle the open interface points as the planning thread suggests?", the owner picked "Yes, as suggested". The suggestion was: "Structs on the same terms. Default methods are proved. No generic interfaces yet. .NET ones like IComparable can be listed on a type, not used as a value's type."

*Only the section above binds. The rest of this page is an explanation, written by an agent.*

## What this means

- **Refused as the type of a value:** `object`, `dynamic`, `ValueType`, `Enum`, `Delegate`, and a type parameter that is not limited to a class, a record or a `[Verifiable]` interface (`where T : Money`).
- **An interface** may be the type of a value only when every type that implements it, in any project that uses Verifiable.NET, is verified and proves the interface's rules. The interface is marked `[Verifiable]`. A type that implements it with no proof is a build error, in unmarked code too.
- The rule is about types someone writes or a variable has. A value that becomes an `object` where nobody wrote a type (`"#" + 5`) is left alone, and so are members the compiler or Verifiable writes, lists of interfaces on a type, and attributes.
- Code that is not marked `[Verifiable]` may use any type.
- A project that does not use Verifiable.NET is outside the guarantee.

## Why

A value of such a type can be of a type nobody proved. The prover then either refuses each use of it, one error at a time, or has to be right about every type there could ever be.

## Example

```csharp
[Verifiable]
public sealed record Note(string Text, object Attachment);     // refused: an attachment of what kind?

[Verifiable]
public sealed record Note(string Text, Attachment Attachment); // fine: Attachment is a closed family of records
```

## What it rules out

- Generic helpers over any `T` in verified code.
- An iterator (`yield return`) in verified code, as its result is an `IEnumerable<T>`. Build an `ImmutableArray<T>`.

## Status

Built (`VER006`). See [Interfaces whose every type is proved](../guides/generics.md#interfaces-whose-every-type-is-proved) for what an interface may hold and what is still refused: a call through one that can come back to its caller, a type test on one, and one inside a contract.
