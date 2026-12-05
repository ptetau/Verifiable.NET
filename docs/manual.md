# Verifiable.NET User Manual

The manual has been split into shorter pages. Start at the [documentation index](README.md), or find the old section below and follow its link.

Every heading of the old manual is kept here, so old links and section numbers still land in the right place.

---

## Getting started

Moved to [Getting started](getting-started.md).

### Install

[Getting started: Install](getting-started.md#1-install). Packages are listed in [Build settings](reference/msbuild.md#packages).

### What the build checks by default

[Getting started: What the build checks by default](getting-started.md#what-the-build-checks-by-default).

### Bring your own Z3

[CI guide: Bring your own Z3](guides/ci.md#bring-your-own-z3) and [Where Z3 is looked for](guides/ci.md#where-z3-is-looked-for).

### Weakened checks (`VER107`)

[CI guide: Weakened checks](guides/ci.md#weakened-checks-ver107).

### Build properties

[Build settings](reference/msbuild.md).

### Runtime boundary checks

[Boundaries: Runtime boundary checks](guides/inbound-ports.md#runtime-boundary-checks).

## 1. Making invalid values unrepresentable (`[TypeAlias<T>]`)

[Domain types: Constrained types](guides/domain-types.md#constrained-types-typealiast).

### What gets generated for you

[Domain types: What the generator writes](guides/domain-types.md#what-the-generator-writes).

## 2. Grouping multi-field business rules (`[Invariant]`)

[Domain types: Multi-field rules](guides/domain-types.md#multi-field-rules-invariant).

## 3. Proving method behavior for all inputs (`Spec.*`)

- Contracts: [Contracts](guides/contracts.md).
- Cross-assembly verification: [Cross-assembly contracts](guides/cross-assembly.md).
- Constructors, equality, `with`, null, patterns, enums: [Language reference](reference/language.md).
- Generics: [Generics](guides/generics.md).

### Proving loops (`Spec.LoopInvariant` & `Spec.Decreases`)

[Loops and recursion](guides/loops-and-recursion.md).

### Recursion

[Loops and recursion: Recursion](guides/loops-and-recursion.md#recursion).

### Totals (`Spec.Sum`)

[Totals and lemmas](guides/totals-and-lemmas.md).

### Lemmas (`[Ghost]`)

[Totals and lemmas: Lemmas](guides/totals-and-lemmas.md#lemmas).

### Writing contracts with helpers

[Contracts: Helpers inside contracts](guides/contracts.md#helpers-inside-contracts).

### Supported domain primitives & pure pipelines

- [Collections](guides/collections.md)
- [Strings](guides/strings.md)
- [Dates and times](guides/dates-and-times.md) (the old "Calendar types" text)
- [Numbers](guides/numbers.md)
- [Language reference](reference/language.md)
- [Framework members](framework-members.md)

### Integer overflow

[Numbers: Integer overflow](guides/numbers.md#integer-overflow).

### Integer widths, casts and bit operations

[Numbers: Integer widths, casts and bit operations](guides/numbers.md#integer-widths-casts-and-bit-operations).

### `nint` and `nuint`

[Numbers: `nint` and `nuint`](guides/numbers.md#nint-and-nuint).

### Floating point and decimal

[Numbers: Money and `decimal`](guides/numbers.md#money-and-decimal) and [Floating point](guides/numbers.md#floating-point).

## 4. Reading Elm-style compiler errors

[Diagnostics: How to read a message](reference/diagnostics.md#how-to-read-a-message). The nullable-warning suppressor is in the [Language reference](reference/language.md#nullable-warnings-the-prover-removes).

## 5. Validating HTTP and wire data cleanly (`[InboundPort]`)

[Boundaries](guides/inbound-ports.md).

## 6. Tracking work that cannot be dropped (`[MustConsume]`)

[Obligations](guides/obligations.md).

## 7. Choosing where verification applies (Scopes)

[Scope and adoption](guides/scope-and-adoption.md), including [Generated code](guides/scope-and-adoption.md#generated-code).

## 8. Migrating legacy C# safely (`[VerifiableCandidate]` + CodeFixes)

[Scope and adoption: Adopting step by step](guides/scope-and-adoption.md#adopting-step-by-step-verifiablecandidate).

## 9. Asking Formal Questions (`Verifiable.Query` / `verifiable-query`)

[CLI reference](reference/cli.md).

### Exit codes and machine output

[CLI reference: Exit codes](reference/cli.md#exit-codes) and [JSON output](reference/cli.md#json-output).

### Command reference

[CLI reference: All commands](reference/cli.md#all-commands).

## 10. Diagnostic Reference (`VER001`–`VER411`)

[Diagnostics reference](reference/diagnostics.md).

## 11. Worked Samples

[Samples](../samples/README.md).

## 12. Clause IDs and coverage (`clause:`, `verifiable.clauses.json`)

[Spec traceability: Clause IDs and coverage](guides/spec-traceability.md#clause-ids-and-coverage).

### Contract lock

[Spec traceability: The contract lock](guides/spec-traceability.md#the-contract-lock).

### Attestation (`verifiable-query attest`)

[CI guide: Attestation for a release](guides/ci.md#attestation-for-a-release).

### Holes: bodies not written yet

[Spec traceability: Holes](guides/spec-traceability.md#holes-bodies-not-written-yet).

## 13. Contract export (`verifiable-query export`)

[Contract export format](reference/contract-export.md).

## 14. One-answer check (`[AnyValidResult]`, `VerifiableRequireOneAnswer`)

[Spec traceability: The one-answer check](guides/spec-traceability.md#the-one-answer-check).

## 15. Dated rules, migrations, effects and model tests

- [Rules that change over time](guides/changing-rules.md): `[ValueTable]`, `[EffectiveFrom]`, `[Migration]`.
- [Boundaries: Effects](guides/inbound-ports.md#effects-for-the-outer-shell-effects): `[Effects]`.
- [Agent guide: Model-versus-database tests](agents.md#model-versus-database-tests-domainmodel): `DomainModel`.
