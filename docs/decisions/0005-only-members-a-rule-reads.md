# 0005: Only a member that a rule reads loses its setter

## Decision

The owner's answer of 15 December 2026, recorded on [#366](https://github.com/ptetau/Verifiable.NET/issues/366) as "the narrow rule":

- A member that an `[Invariant]` reads may not have a public `init` or `set`.
- Other members stay free.

*Only the section above binds. The rest of this page is an explanation, written by an agent.*

## What this means

- "Reads" includes members that the rule reaches through a helper.
- Free members keep `init`, and `with` works on them.

## Why

`with` and object initializers change a value after its constructor ran, so they can skip the check. That matters only for members the rule depends on. Taking setters away from every member would make types harder to use and would make nothing safer.

## Example

```csharp
[Verifiable]
public sealed partial record Account
{
    public Account(decimal balance)
    {
        Spec.Requires(balance >= 0m, "No overdraft.");
        Balance = balance;
        VerifiableEntry.Built(this);
    }

    public decimal Balance { get; }          // the rule reads it: no setter
    public string? Note { get; init; }       // no rule reads it: free

    [Invariant("No overdraft.")]
    public bool NotOverdrawn => Balance >= 0m;
}
```

`account with { Note = "vip" }` is fine. `account with { Balance = -5m }` does not compile.

## What it rules out

- An error on a member that no rule reads, because of its type, its setter or what it holds. This includes a list that can change.

The tool may still notice such a member. It then keeps the full check at entry for that type, and does not refuse the code.

## What we turned down

- **Get-only members everywhere** in a type with a rule. Simpler to explain, but it refuses code that is safe.

## What it costs

The analyzer must work out what a rule reads, through helpers too. When it cannot tell, it keeps the entry check and does not refuse.

## Status

Partly built. The analyzer finds what a rule reads, and `VER010` is an error for a setter on those members, since [0004](0004-no-hidden-change-to-user-code.md) is required. A member that no rule reads is at most information there.
