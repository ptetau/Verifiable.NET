# 0017: C# added to the subset

## Decision

Owner, 28 December 2026. Asked to decide on eleven additions to the supported C#, each with the choices "Yes", "Later" and "No", the owner picked:

| Addition | Answer |
| --- | --- |
| A `switch` over a closed family of records | Yes |
| A rule that names any checked method | Yes |
| A `switch` expression inside a rule | Yes |
| `foreach` with no `Spec.LoopInvariant` | Yes |
| `string` is not null unless it says `string?` | Yes |
| Spread in a list | Yes |
| Text built with `$"…"` from strings | Yes |
| More LINQ | Yes |
| Lambdas with a body, and method names as lambdas | Yes |
| 128-bit numbers in `[TypeAlias]` and `Spec.Sum` | Yes |
| Comparing text without regard to case | No |

The questions, their explanations and the answers are in the owner's proposal document: https://claude.ai/artifact/UkySAjW5bLUtrwiUZGGfaZ

*Only the section above binds. The rest of this page is an explanation, written by an agent.*

## Why

Each was met as ordinary business code that the tool refused. The subset stays a chosen one ([0001](0001-a-chosen-subset.md)): these are now chosen.

## What this means

- Each addition lands with programs that prove, and programs that are still refused.
- **`foreach` with no invariant.** The loop is accepted. A proof about what the loop worked out still needs an invariant.
- **Text from `$"…"`.** The parts are text. Numbers and dates stay refused, because how they print can depend on the machine's settings.
- **`string`.** A method trusts that a `string` parameter is not null, and proved callers must show it. Unchecked callers are the subject of [0002](0002-hard-boundary.md).

## What we turned down

- **Comparing text without regard to case** (`StringComparison.OrdinalIgnoreCase`). Turn both sides into capitals first and compare those.

## Status

Partly built.

- Built: `foreach` with no `Spec.LoopInvariant`; spread in a list, of an `ImmutableArray<T>` or `ImmutableList<T>` with the same item type; a `switch` expression inside a rule; a rule that names a checked method, when the result is a simple value and the method can't tell apart values the prover takes as equal; a `switch` over a closed family of records, when the family is not generic and no case holds the family again; text from `$"…"`, when every part is a `string` or a `char`; from "more LINQ", sorting (`OrderBy`, `ThenBy`, `Order` and their descending forms).
- Not built: the rest of "more LINQ" (`GroupBy`, joins), and the other three.
