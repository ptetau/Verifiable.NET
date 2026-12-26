# 0010: A call that may land in unchecked code is refused

## Decision

Owner, 22 December 2026, on calls of a static interface member through a type parameter:

> refuse the calls A

Owner's answer of 23 December 2026, recorded on the tracker [#378](https://github.com/ptetau/Verifiable.NET/issues/378): also refuse a call to a method that is marked `[Verifiable]` but has no code to check.

*Only the section above binds. The rest of this page is an explanation, written by an agent.*

## Why

A proof about a call uses the code, or the contract, that the prover can see. If other code can run in its place, the proof is about the wrong code.

## Example

```csharp
public interface ICounts<T> where T : ICounts<T>
{
    static virtual int Seven() => 7;
}

[Verifiable]
public static class Generic
{
    public static int Get<T>() where T : ICounts<T> => T.Seven();
}
```

It was possible to prove that `Get` returns 7. But a type can bring its own `Seven` that returns 0, and nobody checked that type. Now the call inside `Get` is refused.

The second case is the same idea. An abstract method marked `[Verifiable]` has no code, so the mark proves nothing about the code that will run.

## What it rules out

- `T.Member()` in proved code where `T` is a type parameter, `[PureAxiom]` members included.
- Taking the `[Verifiable]` mark as proof where there is no body.

A call on a named, checked type is fine.

## What we turned down

- **Allow the call, and check every type that is ever passed as `T`.** More code could be proved, but it is a much larger build that must also look into other libraries. The owner's choice leaves room to add this later. It needs a new decision.

## What it costs

Generic code written this way cannot be proved.

## Status

Calls through a type parameter: built. Calls to a `[Verifiable]` method with no code: approved, not built yet ([#363](https://github.com/ptetau/Verifiable.NET/issues/363)).
