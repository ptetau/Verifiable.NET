# What is supported, refused and trusted

Verifiable.NET sorts everything it meets into three groups:

| Group | Meaning | You see |
| --- | --- | --- |
| **Supported** | The prover has an exact model of it. Claims about it are proved or refuted. | Nothing, or `VER102` with a counterexample. |
| **Refused** | The prover has no model of it. It does not guess. | `VER101` or `VER006` (or a gatekeeper rule `VER001`–`VER005`). |
| **Trusted** | It is assumed correct and not proved. | Nothing. This is the part to know about. |

The promise is **soundness**: the tool never reports a false claim as proved. The price is that it refuses code it cannot model, and that some true claims are too hard for the solver (`VER103`). Both of those fail the build. Neither passes silently.

## What a passing build means

For every `[Verifiable]` method, for **every** input that meets its preconditions and its parameter types' rules:

- each `Spec.Ensures` holds when the method returns;
- each `[Invariant]` and `[TypeAlias<T>]` rule holds for every value the method builds;
- each call meets its callee's `Spec.Requires`;
- no checked arithmetic overflows, nothing divides by zero, no index is out of range, no `null` is dereferenced, no `switch` expression falls through;
- every loop and recursion ends.

## What a passing build does not mean

- **Nothing about unverified code.** The shell, controllers, repositories and tests are not proved. They can pass bad input unless you guard the edge. See [Boundaries](../guides/inbound-ports.md).
- **Nothing about whether the contract is the right one.** A weak contract proves little. The [one-answer check](../guides/spec-traceability.md#the-one-answer-check) finds contracts that do not pin down the result.
- **Nothing about time, memory or stack depth.** Termination is proved; how long it takes is not.
- **Nothing about concurrency or I/O.** Verified code cannot do either.

## Supported

| Area | Summary | Details |
| --- | --- | --- |
| Contracts | `Spec.Requires`, `Ensures`, the `When` forms, `Implies`, `ForAll`, `Exists`, `Sum`, loop invariants, termination measures | [Contracts](../guides/contracts.md), [Loops](../guides/loops-and-recursion.md), [Totals](../guides/totals-and-lemmas.md) |
| Domain types | `[TypeAlias<T>]`, `[Refined<T>]`, `[Invariant]`, records, record structs, tuples, enums, `Result<T, TError>` | [Domain types](../guides/domain-types.md) |
| Integers | `byte` to `ulong`, `Int128`, `UInt128`, `nint`, `nuint`, `char`; overflow checked by default; casts, shifts and bit operations | [Numbers](../guides/numbers.md) |
| `decimal` | Exact .NET semantics, including rounding and overflow | [Numbers](../guides/numbers.md#money-and-decimal) |
| `double`, `float`, `Half` | Exact IEEE semantics, with NaN, infinities and signed zero | [Numbers](../guides/numbers.md#floating-point) |
| Strings | Length, indexing, ordinal search and comparison, common transforms, regular expressions, invariant-culture parsing and formatting | [Strings](../guides/strings.md) |
| Collections | `ImmutableArray`, `ImmutableList`, `ImmutableDictionary`, `ImmutableHashSet`, stacks, queues, sorted collections, a set of LINQ operators, read-only spans | [Collections](../guides/collections.md) |
| Dates and times | `DateOnly`, `TimeOnly`, `DateTime`, `DateTimeOffset`, `TimeSpan` as pure values | [Dates and times](../guides/dates-and-times.md) |
| Language | `if`, `switch`, patterns, `with`, constructors, static methods, annotated loops, recursion with a measure, generics whose type parameters are [limited to a class or record](../guides/generics.md#a-type-says-what-it-holds), a derived record or class passed as its base class, `is` and `switch` over a [closed family of records](language.md#closed-families-of-records), members hidden with `new`, indexers whose contract or body reads their arguments | [Language reference](language.md), [Generics](../guides/generics.md), [Base classes](language.md#a-derived-class-used-as-its-base-class), [Members of the same name](language.md#members-of-the-same-name), [Indexers](language.md#indexers) |
| Other assemblies | Verified libraries export their contracts, also those of methods with `in` parameters | [Cross-assembly contracts](../guides/cross-assembly.md) |

The exact list of .NET members is [Framework members](../framework-members.md). **A member that is not listed there is refused.**

## Refused

| What | Diagnostic | Instead |
| --- | --- | --- |
| Mutable classes, settable properties, `ref` / `out`, unsafe code | `VER001` | Records and `with`. |
| `List<T>`, arrays, `Dictionary<K, V>`, `StringBuilder` | `VER002` | Immutable collections. |
| `default(T)` / `new T()` of a constrained type, or of a struct that holds one | `VER008` (and `VER003`) | `From`, `TryFrom`. |
| Clocks, random numbers, `Guid.NewGuid()`, environment, static mutable state | `VER004` | Pass the value in. |
| `throw`, `try` / `catch`, `async` / `await`, `lock`, `goto`, local functions | `VER005` | `Result<T, TError>`, static methods, the shell. |
| Calls to unverified code, delegate types (`Func<>`, `Action<>`), reflection, `dynamic` (calls, and conversions to or from it), P/Invoke | `VER006` | Verify the callee, pass data, or move the call to the shell. |
| A value whose type is `object`, `ValueType`, `Enum`, `Delegate`, an interface that is not `[Verifiable]`, or a `T` with no limit to a class, a record or a `[Verifiable]` interface | `VER006` | Name the type. For one of several kinds, a [closed family of records](language.md#closed-families-of-records). See [Generics](../guides/generics.md#a-type-says-what-it-holds). |
| Framework members with no model | `VER006` or `VER101` | A listed member, or the shell. |
| Culture-sensitive string and number operations | `VER006` | The ordinal and invariant-culture forms. |
| Loops and recursion with no termination measure | `VER101` | `Spec.Decreases`. |
| Virtual calls on a value of a type parameter (a `[Verifiable]` interface's members work); `static virtual` and `static abstract` interface members through one; equality on one in a method other assemblies can call, or for a type argument whose equality is not modelled | `VER101` | `EqualityComparer<T>.Default` in an internal helper, or compare in non-generic code. See [Generics](../guides/generics.md). |
| `x += y`, `x <<= y`, `x++` or `x--` where C# converts `x` or the result with a user-defined conversion | `VER101` | Write the conversion and the operator as separate steps: `x = (T)((int)x + y)`. |
| `with`, `==` or deconstruction on types whose compiler-written code cannot be confirmed | `VER101` | Sealed records; compare or read the fields. |
| `==` or `Equals` on a record whose base record declares its own `Equals` or `EqualityContract`, or on a type with storage the model does not hold (a property over the `field` keyword with a hand-written accessor, a partial property, a `[Ghost]` member), or on a type that implements `IEquatable<T>.Equals` explicitly; a hashed key (or `Distinct` item) whose type, bases or fields declare their own `GetHashCode`; a `[TypeAlias<T>]` or `[Refined<T>]` struct that declares its own `Equals`, `GetHashCode` or `IEquatable<T>` implementation | `VER101` | Compare the fields; use auto-properties; let the compiler write `Equals` and `GetHashCode`. See [equality](language.md#records). |
| Assigning a partial property; `new` with a partial constructor; calling a partial method with no implementation or a generic partial method | `VER101` | An auto-property, an ordinary constructor or method. See [partial members](language.md#what-is-known-after-new). |
| A call to a `[Conditional]` method; a `[Ghost]` lemma call or a `Spec.*` call with an argument that changes state (`Lemma(i++)`, `Spec.Requires((x = 1) == 1)`, `x ??= 1`) | `VER101` | Remove `[Conditional]`, or move the call out of verified code; change state before the lemma call or contract. See [contracts change nothing](../guides/contracts.md#where-contracts-go). See [`[Conditional]` methods](language.md#what-is-known-after-new). |
| Deconstruction or a positional pattern that reads a computed member hiding a stored one, or a constructor parameter that names a member two stored members share (one hides or overrides the other) | `VER101` | Give the members different names. Reading, initializers, `with`, `base.X` and deconstruction of stored members are modelled. See [members of the same name](language.md#members-of-the-same-name). |
| A member of a C# 14 extension block that reads the block's receiver parameter (`extension(S s) { int Same => s.X; }`) | `VER101` | Write a static method that takes the value as a parameter. |
| A class whose primary constructor calls a base constructor (`class D(int x) : B(x + 1)`), at `new` | `VER101` | Use a record, or a class with no base class. |
| A cast that tests the runtime type (`(Square)s`, `s as Square`, `(Square)(object)s`, `(Square)(IMark)s`, unboxing `(int)o`, also inside a collection builder or LINQ call, or a helper), a type test for another class (unless the base is a [closed family of records](language.md#closed-families-of-records)), or using a derived class as its base when a member hides a base field | `VER101` | Take the derived type where the value is made; read the base fields. See [base classes](language.md#a-derived-class-used-as-its-base-class). |
| A call into another assembly whose precondition could not be exported | `VER006` | Make the helper public in the library. |

Each guide lists the refusals in its area. The gatekeeper rules are in [Scope and adoption](../guides/scope-and-adoption.md#what-verified-code-may-not-do).

## Trusted

These are assumed, not proved. A mistake in one of them could let a false claim pass. [The Trusted Core](../trusted-core.md) has the full list and how each part is tested.

**Trusted by design:**

| What | Why |
| --- | --- |
| Z3 | Its `sat` / `unsat` answers are taken as correct. |
| The C# compiler (Roslyn) | Its control-flow graph and types are taken as correct. |
| The translation from C# to formulas | The largest trusted part. It is tested (including against the real CLR on random programs), not proved. |
| The models of framework members | Written by hand and covered by tests, not proved. |
| The Verifiable generators' output | `From`, the `[InboundPort]` gates, `[MapTo]` projections, value-table lookups and rule dispatchers are not analysed. Callers rely on their contracts. |
| A library's exported contract metadata | It is taken to be what the library's own build proved. A hand-written metadata attribute would be believed. |

**Trusted because you said so:**

| What | Risk |
| --- | --- |
| `[PureAxiom]` methods | The contract is assumed without checking the body. A wrong axiom makes every proof that uses it worthless. `attest` lists them all. |
| `[Unverifiable]` code | Not proved. Verified code cannot call it. |
| Values handed in by unverified code | A record with an `[Invariant]` built by the shell is assumed valid. So is a non-null reference parameter (verified callers must prove the value they pass is not null, #268; unverified ones are not checked). Guard the edge with an `[InboundPort]` or [runtime boundary checks](../guides/inbound-ports.md#runtime-boundary-checks), whose entry guards check every such fact where a proved member starts. |
| Collections handed in | A read-only span or memory is assumed not to change while the method runs. (An `ImmutableDictionary`, `ImmutableHashSet` or sorted collection is no longer assumed to use the default comparer: a lookup on one needs `Spec.Requires(s.KeyComparer == EqualityComparer<T>.Default)`, #267.) |
| `Checked`, `CompilerWritten`, `Generated` and `CheckedBuild` metadata of other assemblies | Taken as written by Verifiable's generators in a build that passed with every check at full strength. A hand-written `[assembly: VerifiableContractMetadata]` attribute, or a file posing as a generator's, is `VER108` and makes the build write a withheld `CheckedBuild` entry, which callers believe over a positive one; in a build without the Verifiable analyzers' assembly, entries written by hand mislead the prover. |

**Settings that turn checks off:**

`VerifiableAllowMissingZ3`, `VerifiableAllowWeakenedProofs`, `VerifiableScope`, `<RunAnalyzers>false</RunAnalyzers>`, and suppressions. The build reports most of them (`VER107`). [`verifiable-query attest`](../guides/ci.md#attestation-for-a-release) reports all of the ones it can see in the project files and fails on any.

**What is proved about the tool itself:** the small kernel that turns a solver answer into a verdict (`src/Verifiable.Core`) is verified by Verifiable.NET on every build. See [The Trusted Core](../trusted-core.md).
