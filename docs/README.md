# Verifiable.NET documentation

New here? Read [Getting started](getting-started.md). It takes about five minutes.

## Start

| Page | What it covers |
| --- | --- |
| [Getting started](getting-started.md) | Install, a first proof, a first failure and its fix. |
| [What is supported, refused and trusted](reference/supported.md) | One page on what the tool does and does not do. |
| [Troubleshooting](troubleshooting.md) | What to do when a proof fails, the solver gives up, or code is refused. |

## Guides

Day-to-day use, with examples you can copy.

| Guide | What it covers |
| --- | --- |
| [Contracts](guides/contracts.md) | `Spec.Requires`, `Spec.Ensures`, quantifiers, helpers, what is checked without a contract. |
| [Domain types](guides/domain-types.md) | `[TypeAlias<T>]`, `[Invariant]`, records, `Result<T, TError>`, `[MapTo]`, `[NonDefault]`. |
| [Loops and recursion](guides/loops-and-recursion.md) | `Spec.LoopInvariant`, `Spec.Decreases`, `foreach`, recursion. |
| [Totals and lemmas](guides/totals-and-lemmas.md) | `Spec.Sum` and `[Ghost]` lemmas. |
| [Numbers](guides/numbers.md) | Overflow, arithmetic modes, `decimal`, casts, bit operations, floating point, the math library. |
| [Collections](guides/collections.md) | Immutable collections, LINQ, dictionaries and sets, spans. |
| [Strings](guides/strings.md) | Strings, `char`, regular expressions, parsing and formatting. |
| [Dates and times](guides/dates-and-times.md) | `DateOnly`, `DateTime`, `TimeSpan` and the rest. |
| [Generics](guides/generics.md) | What generic code can and cannot prove. |
| [Scope and adoption](guides/scope-and-adoption.md) | Where verification applies, the purity rules, `[PureAxiom]`, moving a legacy codebase in with `[VerifiableCandidate]`. |
| [Boundaries](guides/inbound-ports.md) | `[InboundPort]`, runtime boundary checks, `VER008`, `[Effects]`. |
| [Obligations](guides/obligations.md) | `[MustConsume]`: work that must not be dropped. |
| [Cross-assembly contracts](guides/cross-assembly.md) | How a verified library's contracts reach the projects that use it. |
| [Rules that change over time](guides/changing-rules.md) | `[ValueTable]`, `[EffectiveFrom]`, `[Migration]`, `data`, `impact`. |
| [Spec traceability](guides/spec-traceability.md) | Clause IDs, the contract lock, holes, the one-answer check. |
| [CI, caching, attestation and the IDE](guides/ci.md) | Build setup, Z3, the proof cache, `attest`, IDE settings. |

## Reference

| Page | What it covers |
| --- | --- |
| [Diagnostics](reference/diagnostics.md) | Every `VER` ID: meaning and usual fix. |
| [Language reference](reference/language.md) | How C# features are modelled: constructors, null, equality, `with`, patterns, enums. |
| [Framework members](framework-members.md) | Every .NET member verified code may call, what it can throw, and what you must then prove. Generated from the analyzer's own table. |
| [`verifiable-query` commands](reference/cli.md) | Every command, its options, exit codes and schema. |
| [Build settings](reference/msbuild.md) | MSBuild properties, environment variables, `.editorconfig` keys, packages. |
| [Contract export format](reference/contract-export.md) | The JSON written by `verifiable-query export`. |
| [JSON schemas](schemas/) | One schema per command. |

## Background

| Page | What it covers |
| --- | --- |
| [Decision register](decisions/README.md) | The key decisions about how the library behaves, why they were made, and what was turned down. Only the owner changes them. |
| [The Trusted Core](trusted-core.md) | Which code decides "proved", how it is checked, and what is still trusted. |
| [Readiness](readiness.md) | The bar Verifiable.NET must meet before it is called ready, and the gate that checks it. |
| [Agent guide](agents.md) | Using the tool from an AI agent or a pipeline: agent mode, JSON payloads, context packs, MCP. |
| [`llms.txt`](../llms.txt) | A single-file summary for language models. |
| [Samples](../samples/README.md) | Three complete applications. |

The old single-page manual is now [an index](manual.md) that points each of its sections to its new page.
