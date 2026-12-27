# 0004: Generated code never changes how a user's type behaves

## Decision

The owner first chose short records, where generated code would add the check behind the scenes. When it became clear what that meant, the owner asked, on 24 December 2026:

> Oh, are we changing the users code? Where else we do that?

Two answers were offered: keep short records, where "the record behaves differently from what its source shows" (A), and explicit constructors, where "everything is visible in the user's own code" (B). On 25 December 2026 the owner chose:

> Explicit constructors

*Only the section above binds. The rest of this page is an explanation, written by an agent.*

## What this means

- A type with an `[Invariant]` writes its own constructor. The last line is `VerifiableEntry.Built(this);`, which runs the generated check.
- We generate only the check that this line calls. A user's type behaves as its source shows.
- We edit a user's file only when the user asks, with a quick fix or `verifiable-query fix --apply`.

## Why

With short records, a user would write an ordinary record, and our generated half would take over its properties. `account with { Balance = 5 }` would stop compiling, and nothing in the user's file would say why. Behaviour that cannot be seen in the source is hard to trust, and trust is what this tool sells.

## Example

```csharp
[Verifiable]
public sealed partial record Account
{
    public Account(int id, decimal balance)
    {
        Spec.Requires(balance >= 0m, "No overdraft.");
        Id = id;
        Balance = balance;
        VerifiableEntry.Built(this);
    }

    public int Id { get; }
    public decimal Balance { get; }

    [Invariant("No overdraft.")]
    public bool NotOverdrawn => Balance >= 0m;

    public Account WithBalance(decimal balance)
    {
        Spec.Requires(balance >= 0m, "No overdraft.");
        return new Account(Id, balance);
    }
}
```

`Balance` has no setter, so the reader can see why `with` does not work on it. `WithBalance` does the same job, and goes through the check.

## What it rules out

- A generator that replaces, hides or adds behaviour to a member the user wrote.
- A positional record with an `[Invariant]`, once the form is required.
- Any edit of a user's file that the user did not ask for.

## What we turned down

- **Keep short records.** Less to write, but the record would behave differently from its source.

## What it costs

Types with a rule are longer. A quick fix writes the form for most records.

## Status

Partly built. The check, the quick fix and the samples are done, and the form is required: `VER010` is an error for a type with a proved rule whose constructor can skip the check (a warning in `[VerifiableCandidate]` code). The work is on [#366](https://github.com/ptetau/Verifiable.NET/issues/366).
