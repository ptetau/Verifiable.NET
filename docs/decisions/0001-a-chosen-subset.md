# 0001: We support a chosen subset of C#, and nothing more

## Decision

Owner, 20 December 2026:

> It's impractical to make all of c# verifiable, so the library picks a flexible subset of functional c# that lends itself to [provability]. We should define, document, and validate that subset at compile time.

Owner, 24 December 2026:

> We should create an analyzer that can tell the user if the subset of c# they are using is compatible with verifiable. We support everything in the subset and nothing more.

> It only applies to regions with verifiable attribute, which should have a warnings mode already.

*Only the section above binds. The rest of this page is an explanation, written by an agent.*

## What this means

- There is one definition of the subset. Each C# construct, type and .NET member is in it or it is not.
- Everything in the subset works. If the analyzer calls code compatible, the prover may not answer "not supported".
- Nothing outside it works by accident. A construct that is not in the definition is refused.
- The analyzer looks only at marked code: errors under `[Verifiable]`, warnings under `[VerifiableCandidate]`.

## Why

C# is large, and parts of it (shared mutable state, reflection, threads) cannot be proved in a useful way. A tool that tries to cover everything gives answers nobody can rely on.

Two parts of the tool can refuse code today: the early rules (`VER001` to `VER006`) and the prover (`VER101`). They can disagree. A user then learns the subset one error at a time, and code that looked fine as a candidate fails when it is promoted.

## Example

A `[VerifiableCandidate]` method with a `while` loop gets a warning that says what is missing (`Spec.Decreases`) while it is still a candidate. The user does not find out only after changing it to `[Verifiable]`.

A claim that is in the subset but too hard for the solver (`VER103`) is a different matter. That is about one proof, not about the subset.

## What it rules out

- Accepting a construct because it happens to work, with no entry in the definition.
- A second list of what is supported, in code or in a document. Documents are generated from the one definition.
- Reporting on code that nobody marked.

## What we turned down

- **Supporting all of C#.** Not practical.
- **Scanning unmarked projects** for how much would fit. The owner limited the analyzer to marked code.

## What it costs

Some code that could be proved is refused until someone adds it to the definition, with a proof that it works.

## Status

Partly built. The rules and the prover both refuse code, but from separate definitions. The single definition is [#368](https://github.com/ptetau/Verifiable.NET/issues/368). For what is supported today, see [What is supported, refused and trusted](../reference/supported.md).
