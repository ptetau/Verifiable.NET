# 0002: Calling proved code means proving the call or using a port

## Decision

The owner asked on 26 December 2026:

> Actually what if we make it a hard req to consume verifiable code, e.g you must either prove its safe consumption yourself, or use a port.

Two answers were offered: a hard rule with an off switch for each project (A), and a hard rule with no off switch, where "every test has to go through ports or be proved" (B). The owner chose:

> B, however as always our errors and tooling helps the agent fix forward

*Only the section above binds. The rest of this page is an explanation, written by an agent.*

## What this means

Code that calls proved code does one of two things:

- **It proves the call.** The calling code is `[Verifiable]`, and the prover checks that each call meets the conditions.
- **It uses a port.** The generated port checks the data, and gives back a valid value or a list of what is wrong.

Anything else is a build error. No setting turns the rule off, for test projects either.

A call that can break nothing needs neither. An example is a method that takes any `int` and has no precondition.

## Why

A proof says: *if the inputs are valid, the result is right*. A precondition is the "if", and it is a demand on the caller. When the caller is not proved, nothing checks the demand. A proof that a caller can break without a word is not worth much, so the rule is part of the deal and not an option.

## Example

We ran this case. `FirstId` was proved to return a number above 0:

```csharp
public static int FirstId(Ledger l)
{
    Spec.Requires(l.Journal.Count > 0, "Not empty.");
    Spec.Ensures<int>(r => r > 0, "Positive.");
    return l.Journal[0].Id;
}
```

Ordinary code then put an empty entry in the journal, `ImmutableList<Entry>.Empty.Add(default)`, and called it. The build passed, and `FirstId` returned 0. With the boundary rule on, the same program does not compile, and the error is on the line that makes the empty entry.

## What the rule reports

It reports the place where something unchecked **happens**:

- a direct call of a member that has a `Spec.Requires`;
- a value that may be `null` where the proof assumes it is not;
- a `default` of a type whose `default` breaks its rule.

It does not report a later use of a value that a port returned, or that a checked constructor built ([0006](0006-check-where-a-value-is-built.md)). Once checked, a value is good everywhere.

## What it rules out

- A project setting, attribute or suppression that lets unproved code call proved code unchecked.
- An error on code that already went through a port. A rule that is wrong most of the time gets ignored.

## What we turned down

- **Keep it optional.** The gap stays open for everyone who does not know the setting.
- **A warning by default.** Better than silence, but a warning can be left in place for years.
- **A hard rule with an off switch for tests.** Easier to adopt, but it can be turned off in real code too.
- **Check every item of a list each time a value is built.** It closes the same gap at run time, but adding 10,000 entries one at a time would take about 50 million checks.

## What it costs

- Existing projects can stop compiling when they upgrade. They can move in steps: `[VerifiableCandidate]` code gets warnings.
- Tests that call proved methods directly must use a port, or be proved.

## What it cannot see

Reflection, `Unsafe`, and projects that do not load the Verifiable analyzers. For those, the optional entry check at run time stays (`VerifiableRuntimeBoundaryChecks`).

## Status

Not built yet. Today the rule is `VER008`, and it is off unless a project sets `VerifiableEnforceInboundBoundary`. Before it becomes the default:

- it must stop reporting values that were already checked. On the samples it gives 448 reports on 246 lines today, and 7 are real;
- ports must carry a `Result` ([0012](0012-ports-carry-result.md));
- every report must show the way forward ([0003](0003-fix-forward.md));
- the explicit constructor form must be required ([0004](0004-no-hidden-change-to-user-code.md)).

The work is on [#364](https://github.com/ptetau/Verifiable.NET/issues/364).
