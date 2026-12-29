# Diagnostics reference

Every Verifiable diagnostic, with what it means and the usual fix.

`verifiable-query explain VER102` prints the same rule with a worked before-and-after example.

- [How to read a message](#how-to-read-a-message)
- [Summary table](#summary-table)
- [Gatekeeper: `VER001`–`VER010`](#gatekeeper-ver001ver010)
- [Proofs: `VER101`–`VER110`](#proofs-ver101ver110)
- [Migrations: `VER112`–`VER114`](#migrations-ver112ver114)
- [Generators: `VER201`–`VER212`](#generators-ver201ver212)
- [Contract quality: `VER301`, `VER302`](#contract-quality-ver301-ver302)
- [Traceability: `VER401`–`VER411`](#traceability-ver401ver411)

## How to read a message

```text
-- PROOF FAILED ------------------------------------------------- Acc.cs

Z3 found inputs that break a postcondition in `Account.Withdraw`.

   |
11 |         return balance - amount;
   |                ^^^^^^^^^^^^^^^^

The postcondition that failed is declared here (Acc.cs:10):

   |
10 |         Spec.Ensures<int>(r => r >= 0, "The balance never goes negative.");
   |         ^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^

Why this rule exists:
    The balance never goes negative.

Contract:
    Postcondition: Spec.Ensures<int>(r => r >= 0, "The balance never goes negative.")

Counterexample:
    balance = 0
    amount = 1
    result = -1

Why the check failed for `r >= 0`:
    Left  (r):  -1
    Right (0): 0
    Expected `-1 >= 0`, which is false.

Fix: Strengthen Spec.Requires(...) preconditions or correct the return value
to satisfy Spec.Ensures(...). Off-by-one boundary: `-1` misses `0` by exactly
1. Check for an off-by-one condition or missing bound.
```

This is the output of `verifiable-query check`. The parts are always the same:

| Part | What it tells you |
| --- | --- |
| Summary line (in `dotnet build`) | One line with the rule ID. For `VER102` it has the obligation, the method and the counterexample. This is what MSBuild shows on the console. |
| Banner (`-- PROOF FAILED ---- File.cs`) | The check and the file. |
| Code excerpt | The exact code, with `^` carets. Multi-line spans use `\|>` gutter markers. |
| Second excerpt | Shown when two places matter: the failing `Spec.Ensures`, `[Invariant]` or callee `Spec.Requires` (`VER102`); where a `[MustConsume]` token was first bound or consumed (`VER007`); an unverified callee in your source (`VER006`). |
| `Why this rule exists` | Your `because` or description text. For gatekeeper rules, a reason that fits the context. |
| `Contract`, `Counterexample` | The contract that failed and concrete input values, with the `result`. |
| `Why the check failed` | Which clause broke, with the evaluated left and right values, and a hint for off-by-one misses. |
| `Fix:` | A concrete next step. |

**Seeing the full message.** MSBuild cuts each diagnostic to one console line. To see everything:

- run `verifiable-query check --project MyProject.csproj` (colour with `--color auto|always|never`; `NO_COLOR` is honoured), or
- build with `-p:ErrorLog=proof.sarif%2Cversion=2.1` and read `runs[].results[].message.text`, or pass the log to `verifiable-query check --sarif proof.sarif`.

`verifiable-query check` and `verifiable-query build` also rewrite ordinary C# compiler errors (`CS*`) in the same layout.

**Typo suggestions.** The CLI and the `[TypeAlias<T>]` generator (`VER202`) add "Did you mean ...?" for near-miss names.

**For agents.** With `VERIFIABLE_AGENT=1`, `VER102` also ends with one line of JSON inside `<verifiable-counterexample>...</verifiable-counterexample>`. See the [agent guide](../agents.md).

`VER112`–`VER114`, `VER204`–`VER210` and `VER401`–`VER408` have plain one-paragraph messages with no banner. `VER408` starts with `HOLE:`.

## Summary table

| ID | Severity | Banner or short name | In one line |
| --- | --- | --- | --- |
| [`VER001`](#ver001) | error | `MUTABLE STATE` | Mutable state or aliasing in verified code. |
| [`VER002`](#ver002) | error | `MUTABLE COLLECTION` | A mutable collection in verified code. |
| [`VER003`](#ver003) | error | `UNCHECKED INITIALIZATION` | `default` or `new T()` skipped a type's rule. |
| [`VER004`](#ver004) | error | `AMBIENT AUTHORITY` | Clock, random numbers, environment, shared state. |
| [`VER005`](#ver005) | error | `DISALLOWED CONTROL FLOW` | `throw`, `try`, `async`, unannotated loop, local function. |
| [`VER006`](#ver006) | error | `UNVERIFIED CALL` | A call the prover cannot see into. |
| [`VER007`](#ver007) | error | `UNCONSUMED OBLIGATION` and others | A `[MustConsume]` token dropped or used twice. |
| [`VER008`](#ver008) | error (mostly opt-in) | `UNCHECKED BOUNDARY CALL` | The shell bypassed a port or gate, or code wrote an alias's `Value`, or verified code made a `default` alias value. |
| [`VER009`](#ver009) | error | The facts a proof assumes where a member starts are not checked at run time | With `VerifiableRuntimeBoundaryChecks`, a proved member does not start with its generated entry guard, the guard cannot reach every part, or code runs before it; in any build, a guard call or file is not the generated one, a guard is called anywhere but first, or a file defines or undefines `VERIFIABLE_RUNTIME_CHECKS`. |
| [`VER010`](#ver010) | error, warning or info | A type's rule is not checked when unproved code builds the value | A value of a `[Verifiable]` type with an `[Invariant]` rule can skip the rule (error; warning in `[VerifiableCandidate]` code), or only keeps the full check at entry (info). |
| [`VER101`](#ver101) | error | `UNSUPPORTED CONTRACT`, `METHOD NOT CHECKED`, `OVERRIDE OF A CONTRACTED METHOD` | Code or a contract the prover cannot model. |
| [`VER102`](#ver102) | error | `PROOF FAILED` | Z3 found a counterexample. |
| [`VER103`](#ver103) | error | `SOLVER COULD NOT DECIDE` | Z3 ran out of budget. |
| [`VER104`](#ver104) | error | `Z3 SOLVER NOT FOUND` | No Z3, so nothing was proved. |
| [`VER105`](#ver105) | error | `CONTRADICTORY PREMISES` | Assumptions that can never hold. |
| [`VER106`](#ver106) | error | `VACUITY CHECK UNDECIDED` | Could not tell whether the assumptions can hold. |
| [`VER107`](#ver107) | error | `PROOF CHECK WEAKENED` | A setting suppresses or lowers a check. |
| [`VER108`](#ver108) | error | Contract metadata is written by hand | A `[VerifiableContractMetadata]`, or a file at a generator's output path, in source; a constrained struct with a part another generator added; an entry or a generated file another generator's output makes wrong, or a file another generator wrote at a Verifiable generator's path. |
| [`VER109`](#ver109) | warning | This build is not recorded as checked | The build withheld its `CheckedBuild` entry, so projects that use it get `VER101`. |
| [`VER110`](#ver110) | error | A Verifiable diagnostic is suppressed | Any Verifiable error is suppressed or lowered anywhere in the compilation, generated files included. |
| [`VER112`](#ver112) | error | Migration cannot be proved total | A `[Migration]` has the wrong shape. |
| [`VER113`](#ver113) | error | Migration drops a field without naming it | An old field is neither read nor in `Drops`. |
| [`VER114`](#ver114) | error | Migration `Drops` list is wrong | A `Drops` entry is read or does not exist. |
| [`VER201`](#ver201) | error | `INVALID CONSTRAINED TYPE` | Wrong modifiers on a `[TypeAlias<T>]` type. |
| [`VER202`](#ver202) | error | `MISSING ISVALID PREDICATE` | No `IsValid` on a constrained type. |
| [`VER203`](#ver203) | error | `INVALID MAPTO PROJECTION` | A malformed `[MapTo]`. |
| [`VER204`](#ver204) | error | Value table gap | A day with no row. |
| [`VER205`](#ver205) | error | Value table overlap | A day with two rows. |
| [`VER206`](#ver206) | error | Invalid value table | The table cannot be read. |
| [`VER207`](#ver207) | error | Invalid dated rule | `[EffectiveFrom]` versions cannot be dispatched. |
| [`VER208`](#ver208) | error | Invalid effects declaration | A malformed `[Effects]` interface. |
| [`VER209`](#ver209) | error | Type derives from a closed effects union | A hand-written case of a generated union. |
| [`VER210`](#ver210) | error | Port parameter cannot be carried | An `[InboundPort]` would lose or not check part of a parameter. |
| [`VER211`](#ver211) | warning | `PRECONDITION NOT EXPORTED`, `TYPE RULE NOT EXPORTED`, `PROPERTY NOT EXPORTED` | Other assemblies will be refused. |
| [`VER212`](#ver212) | info | `POSTCONDITION NOT EXPORTED`, `TYPE RULE NOT EXPORTED` | Other assemblies cannot rely on it. |
| [`VER301`](#ver301) | info | `COMPLEX CONTRACT` | Too many `&&` clauses in one contract. |
| [`VER302`](#ver302) | info | `MISSING CONTRACT EXPLANATION` | No `because` text. |
| [`VER401`](#ver401) | error | Unknown clause | A clause ID that is not in the manifest. |
| [`VER402`](#ver402) | error | Uncovered clause | A manifest clause with no proved construct. |
| [`VER403`](#ver403) | warning | Missing clause ID | A contract with no clause. |
| [`VER404`](#ver404) | error | Invalid clause | An unusable ID or a malformed manifest. |
| [`VER405`](#ver405) | error | Locked contract changed | A contract differs from the lock. |
| [`VER406`](#ver406) | error | Locked member missing | A locked member is gone. |
| [`VER407`](#ver407) | error | Invalid contract lock | A malformed or old-format lock. |
| [`VER408`](#ver408) | error | `HOLE` | A body not written yet. |
| [`VER410`](#ver410) | error (opt-in) | `CONTRACT ALLOWS MORE THAN ONE RESULT` | Two results meet the contract. |
| [`VER411`](#ver411) | warning (opt-in) | `COULD NOT TELL IF THE CONTRACT FIXES ONE RESULT` | The one-answer check was undecided. |

In `[VerifiableCandidate]` code, `VER001`–`VER006` are warnings. See [Adopting step by step](../guides/scope-and-adoption.md#adopting-step-by-step-verifiablecandidate).

## Gatekeeper: `VER001`–`VER010`

These rules keep verified code deterministic and visible to the prover. They do not need Z3.

### VER001

**`MUTABLE STATE`. Error.**

Reported for, in verified code:

- a class that is not a record, or a struct that is not `readonly`;
- a settable property;
- `ref` or `ref readonly` locals, `ref` / `out` parameters, a `ref` return (method or property);
- unsafe code: `unsafe` members and blocks, pointers, `&x`, function pointers (`delegate*`);
- a field-like `event` (a hidden mutable delegate field).

**Fix:** use a `readonly record struct`, or a `record` with `init`-only members and `with` for changes. A code fix does this. A type with an `[Invariant]` rule takes the form of [`VER010`](#ver010) instead.

### VER002

**`MUTABLE COLLECTION`. Error.**

Reported for `List<T>`, `Dictionary<K, V>`, `T[]`, `HashSet<T>`, the interfaces with mutators (`IList<T>`, `ICollection<T>`, `IDictionary<K, V>`, `ISet<T>`), the `System.Collections.Concurrent` collections, `Span<T>`, `Memory<T>` and `StringBuilder`.

`IReadOnlyList<T>` and `ReadOnlySpan<T>` pass this check. But the prover does not read an `IReadOnlyList<T>` it only knows through the interface (`VER101`).

**Fix:** use `ImmutableList<T>`, `ImmutableArray<T>`, `ImmutableDictionary<K, V>` or `ImmutableHashSet<T>`. A code fix does this. See [Collections](../guides/collections.md).

### VER003

**`UNCHECKED INITIALIZATION`. Error.**

`default(T)` or `new T()` skipped the rule of a `[TypeAlias<T>]`, `[Refined<T>]` or `[Invariant]` type.

**Fix:** for a `[TypeAlias<T>]` or `[Refined<T>]`, build the value with `T.From(...)`, `T.TryFrom(...)` or an `[InboundPort]`. A type with an `[Invariant]` has no `From` or `TryFrom`, although the message names them: call its constructor with values that meet the rule. See [Domain types](../guides/domain-types.md).

### VER004

**`AMBIENT AUTHORITY`. Error.**

Reported for:

- `DateTime.Now` / `UtcNow`, `Guid.NewGuid()`, `Random`, `Stopwatch`, `Environment.*`;
- mutable static state;
- a value of a type that holds state shared between threads or set up on first use: `Lazy<T>`, `ThreadLocal<T>`, `AsyncLocal<T>`, and the other `System.Threading` and `System.Threading.Channels` types.

**Fix:** pass the value in as a parameter, read in the calling shell. A code fix can hoist eligible reads; see its limits in [Adopting step by step](../guides/scope-and-adoption.md#adopting-step-by-step-verifiablecandidate).

### VER005

**`DISALLOWED CONTROL FLOW`. Error.**

Reported for:

- a `while` or `do` loop with no `Spec.LoopInvariant` or `Spec.Decreases`;
- an `async` or `Task`-returning method, or `await`;
- `throw`, `try` / `catch`;
- `lock`, `goto`;
- a local function (its body is not analysed).

**Fix:**

- annotate loops with `Spec.LoopInvariant` and `Spec.Decreases` ([Loops and recursion](../guides/loops-and-recursion.md));
- return `Result<T, TError>` instead of throwing (a code fix converts `throw` statements);
- use a `static` method instead of a local function;
- keep `async` and I/O in the shell;
- for a body not written yet, use [`Spec.Hole`](../guides/spec-traceability.md#holes-bodies-not-written-yet) instead of throwing.

### VER006

**`UNVERIFIED CALL` or `OPEN TYPE`. Error.**

Verified code called something the prover cannot see into, or gave a value a type that does not say what it holds:

| Case | Notes |
| --- | --- |
| An unverified method, reflection, `dynamic`, a delegate | |
| A value whose type does not say what it holds: `object`, an interface, or a `T` that is not limited to a class or record | It could be of a type nobody proved. See [Generics](../guides/generics.md#a-type-says-what-it-holds). |
| A framework member with no model | The allowed list is in [Framework members](../framework-members.md). |
| A member of another assembly whose precondition could not be exported | The message gives the reason. See [Cross-assembly contracts](../guides/cross-assembly.md#contracts-that-cannot-be-exported). |
| A member of code a tool marked `[GeneratedCode]` that is not itself `[Verifiable]` | See [Generated code](../guides/scope-and-adoption.md#generated-code). |
| A user-defined operator or conversion (`+`, `==`, `implicit` / `explicit operator`) | It is a call too. It is allowed when its type is `[Verifiable]` (here or in its own assembly), when the compiler wrote it (a record's `==`), or when it is the framework's (`decimal`, `DateTime`, ...). |
| String concatenation with a value that is not a string (`"#" + x`, `s += x`) | It calls `x.ToString()`, which is checked as if written out. A `char` or a `[Verifiable]` type's `ToString` is fine. An unverified one, `object`'s virtual one, or a number's (formatted with the current culture) is refused. |
| Reading a static field or property of a type that is not `[Verifiable]` | The read runs the type's static constructor and initializers first. It is refused when that code does more than compute a value from constants and verified calls. |
| A module initializer that is not proved, in a project with `[Verifiable]` code or one recorded as a checked build | The runtime runs it with no call, before any other code of the assembly. Make it `[Verifiable]`, or trust it by hand: [`[PureAxiom]`](../guides/scope-and-adoption.md#code-the-runtime-runs-with-no-call), or `[assembly: TrustedModuleInitializer]` for one you cannot edit. |
| A finalizer that is not proved, its own or inherited, on a `[Verifiable]` class | It runs with no call, on the runtime's own thread, and an exception there stops the process. Make it `[Verifiable]` (or `[PureAxiom]`), or remove it. |
| `[assembly: TrustedModuleInitializer]` that names no module initializer, or gives no reason | A trust mark must match what it trusts. |
| An `extern` method (`[DllImport]`, `InternalCall`) declared in verified scope, and every call to one | It runs native code there is nothing to prove about. `[PureAxiom]` trusts it on purpose. |
| A delegate type (`Func<>`, `Action<>`, any `delegate`) as a parameter, field, property, return type or local | A delegate holds code the prover cannot see. |

**Fix:**

- mark the callee `[Verifiable]` and give it contracts, or call a verified method instead;
- move the call to the shell around the pure core (the "sandwich split" code fix);
- pass data instead of delegates, or `switch` over an enum;
- mark a deterministic helper you choose to trust [`[PureAxiom]`](../guides/scope-and-adoption.md#trusting-a-method-on-purpose-pureaxiom);
- for a callee in another assembly, make the helpers its precondition uses public there, or write the condition inline.

### VER007

**`UNCONSUMED OBLIGATION`, `DROPPED OBLIGATION`, `OBLIGATION ALREADY CONSUMED`, `OBLIGATION OVERWRITTEN`, `UNTRACKED OBLIGATION`, `BORROWED OBLIGATION`. Error.**

A `[MustConsume]` token was dropped, overwritten, discarded or consumed twice; passed to a method that is not `[ConsumesObligation]`; or stored in an array, tuple, `Nullable<T>`, field or collection.

This rule works in any code, with or without `[Verifiable]`.

**Fix:** on every path, pass the token to a `[ConsumesObligation]` method, return it, or call `Obligation.Discard(token, "why")`. See [Obligations](../guides/obligations.md).

### VER008

**`UNCHECKED BOUNDARY CALL`. Error.**

**In every build, in any code.** A hand-written write of a `[TypeAlias<T>]` / `[Refined<T>]` struct's `Value` is refused: in a constructor or an `init` accessor of the type, `with`, an object initializer, a deconstruction or a compound assignment, in the type's parts and the types nested in it, also under `[Unverifiable]`; in `[VerifiableCandidate]` code it is a warning. `Value`'s `private init` checks nothing. Make a new value instead; a hand-written constructor passes the value to `: this(...)`. Reflection and `Unsafe` are not seen.

**In verified code, in every build.** A `default` of a `[TypeAlias<T>]` / `[Refined<T>]` struct, or of a struct or tuple that holds one, is refused, also where `IsValid` admits the default value:

- `default`, `default(T)`, an optional parameter's default (at the declaration and where the argument is omitted), `this = default`;
- `new T()` with the compiler's constructor, with a part left unset;
- a field or auto-property that nothing is sure to set;
- the result of a library's `...OrDefault` member called with no fallback;

A generic body is not looked into, so a `default` or `new T()` of a type parameter is not `VER008`, also where the type argument is such a struct. The prover holds that code: it does not believe that what a generic member makes of its type parameter keeps the rule, so relying on it is refused (`VER102`) where `IsValid` refuses the default.

An `out` value of a failed `TryFrom` or `TryGetValue` is not refused here; the prover assumes nothing about it (`VER102` where it is relied on).

**Fix:** make the value with `From`, `TryFrom` or the constructor, or pass a fallback.

**In code that is not verified: opt-in with `<VerifiableEnforceInboundBoundary>true</VerifiableEnforceInboundBoundary>`.** Unverified code may break the cage entry contract: the facts the prover assumes when a proved member starts. Any caller that is not proved counts, including Candidate, `[PureAxiom]` and `[Ghost]` code. It is reported when such code:

An argument also counts where C# does not know whether it is null: from code where nullable annotations are off (the calling file, or a library), or after `!`. Enable nullable there, or check the value (`?? throw`).

- calls an `[InboundPort]` method, or any member guarded by `Spec.Requires` (generated `ReadUnchecked` too), directly;
- passes a proved member a value that may be `null`, an undeclared value of a closed enum, or a `default` `ImmutableArray`, itself or in a part up to eight down (the deepest the proof assumes anything of), the `Value` of a `Result` included;
- constructs or mutates an `[Invariant]` type outside the generated `*Port` / `*Gate` wrappers;
- turns a proved member into a delegate;
- makes a `default` value, an array, or a field that is not always set, of a type whose `default` breaks its rules;
- makes a `null` into a place that says it is not null (strings included): a member, an element, an argument, a tuple element or a return value given the constant `null` or `default`, or a `!` value; an array of non-null references made with a size alone. Where the place keeps the value (a member, an element, a constructor, a .NET collection, a proved member), a value C# knows nothing about counts too, as from code where nullable annotations are off. After `!` C# says nothing, so take off a `!` that is not needed. A value carried through more than 32 locals counts as unknown. Only .NET's own `[AllowNull]` and `[MaybeNull]` count: `[MaybeNull]` on a member or a return value, `[AllowNull]` on a parameter, or on a property whose setter is written out (its getter is then held to returning a value that is not `null`). Code that the Razor compiler writes is checked like any other. For `@bind="name"` on a non-nullable `string` of an HTML element, write `@bind:get="name" @bind:set="v => name = v ?? string.Empty"` or declare it `string?`. For `@inject T Name`, write `[Inject] public required T Name { get; set; }` in `@code`, or, for a line in `_Imports.razor` (which cannot hold `@code`), in a base class that it names with `@inherits`. Not every `string` binding is reported: `@bind` with `@bind:after`, and `@bind-Value` on a component, are not. Not seen: those, a `null` that .NET or a library makes (`Array.Resize`, a deserializer, `FirstOrDefault` without `!`), a local or field written more than once and read later, a write to a local, through a `ref` or `out` parameter, `ref` local or `ref` return, a parameter default, a `null!` passed to a .NET parameter of a concrete type, arrays and fields of a type parameter, a member nothing ever sets, and a deconstruction of a value that is not a tuple literal.

**Razor Pages and MVC: the option cannot be turned on yet.** A project with `.cshtml` files does not build with it: Razor writes `= default!` properties (`ModelExpressionProvider`, `Url`, `Component`, `Json`, `Html`, `ViewData`) into each page and view, each is `VER008`, and the generated code cannot be edited. There is no exemption.

Calls, constructors, `with`, property and indexer access, user operators and conversions, and the calls the compiler inserts are all checked.

**Not checked:** a member that nothing sets in a library's type is not reported, neither at `new H()` of a library's class nor in a consumer's class derived from a library's (open on #364).

**Fix:** route the call through `<Type>Port.<Method>`, or validate with `<Type>Gate.TryMarshal(...)`. A fact about the payload of a `Result` is met by no value unverified code makes: only a `[Verifiable]` caller can pass one. Unverified code gets one there only through an `[InboundPort]`: its `*Port` takes the `Result` as a [`RawResult`](../guides/inbound-ports.md#result-parameters) and checks the payload. A code fix rewrites direct port calls. See [Boundaries](../guides/inbound-ports.md#enforce-the-boundary-ver008).

### VER009

**The facts a proof assumes where a member starts are not checked at run time. Error.**

With `<VerifiableRuntimeBoundaryChecks>true</VerifiableRuntimeBoundaryChecks>` the build checks, where each proved member starts, every fact of the cage entry contract its proof assumes about its receiver and parameters and about every part of them: non-null references, declared members of closed enums, non-default `[NonDefault]` arrays, `IsValid` of type aliases (a `default` one too) and the `[Invariant]` rules. What the construction check of a class with a rule already read is not asked again ([Runtime boundary checks](../guides/inbound-ports.md#runtime-boundary-checks)). The checks are a generated entry guard, which the member calls as its first statement: `VerifiableEntry.Withdraw(this, amount);`. A broken fact throws `PreconditionViolationException`, as a broken `Spec.Requires` does. It is reported when, with the property on:

- a proved member that assumes such a fact does not start with its guard (an expression-bodied one needs a block body);
- the type, or a type it is nested in, is not `partial`, so the generator cannot add the guard class to it;
- a part the proof relies on cannot be reached by the guard (a type it cannot name, a field it cannot read, a primary-constructor parameter kept by the compiler);
- the guard could check a part only by running code it does not own, which could change what it checked: the items of an interface (`IReadOnlyList<T>`), of a wrapper over a collection (`ReadOnlyCollection<T>`) or of a `ReadOnlyMemory<T>` (its `Span` may call a `MemoryManager<T>`), an `[Invariant]` member that is not proved, that a derived type may override, or that the value's type overrides or hides, or an `IsValid` that is not proved (take a `List<T>`, an array or an immutable collection, and seal the type or the member);
- a primary constructor relies on the facts in member initializers or base-constructor arguments: it has no body to start with a guard;
- an argument of a constructor's `base(...)` or `this(...)` call computes with the constructor's parameters (it runs before the guard; passing a parameter as it is is fine);
- the member is an iterator: its body, the guard included, runs only when the sequence is first enumerated.

In every build it is reported when:

- a leading `VerifiableEntry.Name(...)` call is not the guard generated for its member, given the member's own receiver and parameters in order;
- a guard is called anywhere else (not as the first statement of a member, or inside an expression): its arguments run only with the property on, so the prover refuses such a call too;
- a file has `#define` or `#undef VERIFIABLE_RUNTIME_CHECKS`: the compiler keeps or drops each guard call and `Spec.Requires` check by the symbol where it is written, so the build's setting must hold in every file;
- a guard file is not exactly what the generator writes for the compilation that is proved (another generator wrote or changed it, or changed the types it checks).

The prover takes a member's leading guard call for a check that changes nothing, so all of these must hold for that to be true.

**Fix:** make the type `partial` and add the call the message gives as the member's first statement. Without the property the calls are removed by the compiler and the guards compile to nothing. See [Run-time boundary checks](../guides/inbound-ports.md#runtime-boundary-checks).

### VER010

**A type's rule is not checked when unproved code builds the value. Error.**

Reported on a `[Verifiable]` class, struct or record with a proved `[Invariant]` rule when the type's own declaration or code lets a value skip the rule, or break it later. It is an **error** where one of these holds, and the message lists each one that does, with what to write:

- the type, or a type it is in, is not `partial`, or it is file-local, is nested in an interface, or has its own member named `VerifiableEntry`, so the check cannot be written;
- it declares no constructor, is a positional record or has a primary constructor, or a constructor does not end with the [construction check](../guides/domain-types.md#construction-check), can `return` before it, lets `this` out before it, or has no body to read;
- it is a struct with no `public` `[JsonConstructor]` where System.Text.Json is referenced, or a struct that is not `readonly`, or a class that is not `sealed`, has a finalizer, or has a base class that is not an `abstract` class of the project with no finalizer that stores nothing and lets `this` out nowhere (a case of a union has such a base, and the check runs the rules it declares);
- a member the rule reads can be set after the check (`init`, `set`, `[JsonInclude]`, a write in a method, an event or a `ref` field) or holds content that can change, or code assigns `this` outside a constructor. An `abstract` class holds what its cases hold: it must be closed, with `private` constructors and each derived class nested in it, derived from it with its own type parameters, and with none of its own. A member whose type is too large to read through (more than 256 types, or a type written with more than 64) counts as content that can change.

It is a **warning** in a `[VerifiableCandidate]` type. Like each Verifiable error, it cannot be lowered or suppressed ([`VER107`](#ver107)); this holds for the information form too. A project that set `VER010` to `none` to hide the older hint therefore now fails; remove the setting. `verifiable-query check` reports the error and the warning.

It is **information**, and nothing fails to build, where no line above holds and the type still keeps the full check at entry: for example a member no rule reads that can be set or can change (such a member stays free), or a rule that calls code that cannot be read. `[TypeAlias<T>]` types, which check their own constructor, and abstract types are not reported.

```csharp
using System.Text.Json.Serialization;
using Verifiable.Contracts;

[Verifiable]
public readonly partial record struct Stay
{
    [JsonConstructor]
    public Stay(int nights)
    {
        Spec.Requires(nights >= 1, "A stay is at least one night.");
        Nights = nights;
        VerifiableEntry.Built(this);
    }

    public int Nights { get; }

    [Invariant("A stay is at least one night.")]
    public bool AtLeastOne => Nights >= 1;
}
```

**Fix:** see the [migration note](../guides/domain-types.md#migrating-a-positional-record). The quick fix (and `verifiable-query fix --rule VER010 --apply`) writes this form, without the `Spec.Requires`, from a positional record: camelCase parameters, get-only properties, `[JsonConstructor]` on a struct where System.Text.Json is referenced, and `partial`. It does not add `readonly` to a struct that lacks it; add it yourself. Parameter defaults, attributes, comments and XML docs move with their members. To a constructor the type declares it only adds the check. With the fix on a positional record, each `with` on the type becomes a constructor call, and named arguments take the new names, in every project of the solution that references it.

Before it is offered, the project and the projects that reference it are compiled as rewritten. It is **not offered** where one of them then has an error or a warning it did not have (a `with` on a type parameter, the record's `Deconstruct` taken as a delegate), or where the result might not do what the code did:

- the type has a base class, or (a class) a type derives from it;
- a property that would become get-only is set, in an initializer or an assignment;
- the record's `Deconstruct` is used (verified code cannot declare one: `out` is `VER001`);
- a `with` on a type with other state, a hand-written copy constructor, or a public unsealed record class;
- a `with` whose receiver is not a local, a parameter or `this`, that holds a comment or a directive, that a new value writes, or, on a class, that sets every member;
- a new value of a `with` runs code (a call, `new`, a property other than the record's own, `await`, an operator of your own) and the receiver could change under it: a lambda, local function or query writes it, a reference to it is kept, it is a `ref` or a primary-constructor parameter, `this` of a struct, or the struct is not `readonly`;
- a new value runs code and the receiver is a class not known to be non-null (nullable warnings off, maybe null, or assigned with `!`): a null one would throw only after that code;
- JSON would not read or write what it did: a struct parameter's default is not its type's default (`0.00m` is not `0m`), a struct has a member initializer, a parameterless constructor or a `[JsonExtensionData]` parameter, a class has a public parameterless constructor, or another constructor has `[JsonConstructor]`;
- a file of the solution names `IgnoreReadOnlyProperties`, `XmlSerializer`, any name that contains `DataContract` (the serializers, their settings and resolvers, `[DataContract]`) or Newtonsoft (its namespace, or `JsonConvert`), or, for a struct, `RespectRequiredConstructorParameters`, `PreferredObjectCreationHandling` or `JsonObjectCreationHandling`;
- disabled `#if` code in one of those projects says `with`, `var (`, `) =`, `) in`, `Deconstruct`, the type's name or a member's name: the compiler did not read it;
- an attribute on a parameter, other than `[CallerArgumentExpression]` (which takes the new name), holds a parameter's name;
- a file to edit is generated (`.g.cs` or `// <auto-generated`);
- a rule reads a member that has `init` or `set`, a field that is not `readonly`, or is in unproved code;
- the record declares a member named like a parameter, an initializer reads a parameter, an interface asks for a setter, a `[MapTo]` writes to the struct, a struct property is `[JsonIgnore]`;
- a constructor has a `return`, or one that chains with `this(...)` does more or is called by proved code;
- `VERIFIABLE_RUNTIME_CHECKS` is defined and a parameter is not a plain value: the new constructor would need an entry guard.

It cannot see code outside the solution, or reflection over constructor parameter names. **Other tools that work by reflection and need a setter (mappers, binders, ORMs, other serializers) are not detected.** `verifiable-query fix` loads one project: for a type visible outside it, the fix carries a `note` that other projects were not read. With `--project` it cannot tell whether the build lets another assembly see internal types, so they carry the note too.

## Proofs: `VER101`–`VER110`

### VER101

**`UNSUPPORTED CONTRACT`, `METHOD NOT CHECKED`, `OVERRIDE OF A CONTRACTED METHOD`. Error.**

The prover could not turn a contract or some code into a formula. It refuses rather than guess. Common causes:

| Cause | Fix |
| --- | --- |
| A `while`, `do` or `for` loop with no `Spec.Decreases` | Add a termination measure. A code fix does this: it writes `n - i` for `for (...; i < n; i++)` (and the mirrored, `<=`, `>` and `>=` forms), or a `Spec.Decreases(/* TODO measure */ TODO_MEASURE, ...)` placeholder that does not compile until you choose the measure. |
| A recursive method with no `Spec.Decreases` | Add one at the top of the method. The same code fix uses the parameter that every recursive call passes as `p - c`, `p / c` or `p >> c`, or `limit - p` when a call passes `p + c` and `limit` unchanged. |
| `Spec.LoopInvariant` outside a loop, or below another loop-body statement | Move it to the top of the loop body. |
| A `Spec.Requires` / `Spec.RequiresWhen` that is not in the [leading contract block](../guides/contracts.md#where-contracts-go) (inside a branch, loop, lambda or local function, or after an ordinary statement) | It is not a precondition. Move it to the top, use `Spec.RequiresWhen(condition, requirement, because)`, or use an `if` guard in callers. |
| `Spec.Ensures<T>` with the wrong return type | Match the method's return type. |
| A language feature or framework member with no model | See the guides for [what is supported](../README.md#guides), or move the code to a helper outside verification. |
| Equality, `is null` or virtual calls on a value of a type parameter | See [Generics](../guides/generics.md). |
| A read through a getter with preconditions, or an assignment through an accessor with a body | Put the check on a constructor or method. |
| `INVARIANT OVER MUTABLE MEMORY`: an `[Invariant]` that reads the items of a `ReadOnlyMemory<T>`, `Memory<T>`, span, array or `ArraySegment<T>`, or hands one to code it cannot see (#323) | Store the items in an `ImmutableArray<T>` and state the invariant over that. Code outside the verified code can change the array under a view after the value is checked. Its `Length` and `IsEmpty` are fine. A view kept in a base type's field, or in a field typed by a type parameter, counts. Code that builds the `ImmutableArray<T>` with `ImmutableCollectionsMarshal.AsImmutableArray` must not write the array afterwards: that is trusted, not checked. |
| Code of another assembly that its metadata does not record as checked: a method, accessor, operator or constructor of a library that is not `[Verifiable]`, was built without the Verifiable analyzers (or with any check weakened: `VerifiableAllowWeakenedProofs`, `VerifiableAllowMissingZ3`, `VerifiableScope`, a Verifiable diagnostic lowered or switched off), or was built before #250; a record member the compiler wrote that calls such code; or the static initialization of such a type or of a base type of it | Make that code `[Verifiable]` and rebuild the library with this version, or move the use to code outside verification. See [Cross-assembly contracts](../guides/cross-assembly.md#code-the-library-checked). |

**Severity.** Always an error (#250). Callers, in this assembly or another, are proved as if each call returns normally with a value of its declared type, and a method that was not checked has not earned that (`private static Square Down(object o) => (Square)o;` throws, `s is Square q ? q : null!` gives `null`). A call can be reached in ways no search of the source finds (the compiler calls an interpolated string handler's `AppendFormatted`, a query expression's `Select`, a collection builder), so whether anything calls the method does not matter. A method with no contracts whose code cannot be translated is reported as `METHOD NOT CHECKED`. Rewrite it with supported code, or mark it `[Unverifiable]` if it needs no proof: callers in verified code are then refused (`VER006`). Before #250 such a method was a warning when nothing in the project seemed to call it.

A method that was fully modelled and has nothing to prove is passed over in silence.

### VER102

**`PROOF FAILED`. Error.**

Z3 found inputs for which a contract or safety check fails. The message gives the counterexample and your `because` text.

The **obligation kind** says what failed:

| Kind | Meaning | Usual fix |
| --- | --- | --- |
| `Postcondition` | A `Spec.Ensures` does not hold on some path. | Fix the body, or add the missing `Spec.Requires`. |
| `Precondition` | A call does not meet the callee's `Spec.Requires`. | Guard the call, or require more of your own caller. |
| `TypeInvariant` | A value made here breaks its type's `IsValid` or `[Invariant]`. | Check before building, or use `TryFrom`. |
| `Overflow` | Arithmetic may overflow. | Bound the inputs. See [Integer overflow](../guides/numbers.md#integer-overflow). A code fix adds `Spec.Requires` bounds for an `int` or `long` `a + b`, `a - b` or `a * b` over parameters and literals. |
| `DivisionByZero` | A divisor may be zero. | Require or check a non-zero divisor. |
| `CollectionBounds` | An index may be out of range, or a collection may be empty. | Require or check the index or `Count`. |
| `NonNullCheck` | A value may be `null` where it is dereferenced. | Require or check non-null. |
| `LoopInvariantEntry` | The invariant is false before the first iteration. | Weaken the invariant, or add a precondition. |
| `LoopInvariantStep` | One iteration does not keep the invariant. | Strengthen the invariant with the fact the step needs. |
| `LoopDecreasesEntry`, `LoopDecreasesStep` | The measure may be negative, or does not go down. | Pick a measure that falls on every iteration. |
| `RecursionDecreases` | A recursive call does not make the measure smaller. | Fix the measure or the call. |
| `SwitchExpressionException` | A switch expression may match no arm. | Add a default arm, or turn on [closed enums](language.md#enums). |

More help: [Troubleshooting](../troubleshooting.md#a-proof-fails-ver102).

**Code fixes for the proof rules.** Two code fixes only add contracts. The analyzer then checks the result as it checks any code, so a fix cannot make an unsound proof. Neither adds `[UncheckedArithmetic]`, `unchecked`, a pragma or any other way to switch a check off.

| Fix | Rule | What it adds |
| --- | --- | --- |
| `AddDecreasesCodeFixProvider` | `VER101` (no `Spec.Decreases`) | `Spec.Decreases(measure, because)` at the top of the loop body, after its other loop contracts, or in the method's leading contract block. When no measure is obvious, a placeholder that does not compile. |
| `AddOverflowPreconditionCodeFixProvider` | `VER102` `Overflow` | `Spec.Requires` bounds on the parameters of the sum, difference or product, after the existing `Spec.Requires` calls. For two `int` parameters: `-1000000000..1000000000` for a sum or difference and `-46340..46340` for a product (`long`: `-4000000000000000000L..4000000000000000000L` and `-3037000499L..3037000499L`). For a parameter and a literal, the exact bound. |

The overflow fix declines when an operand is not a parameter, when the method assigns to the parameter, or when the expression is more than one operation (`(a * b) + c`). The bounds it picks are safe, not the widest; widen them by hand if your callers need it. Both fixes appear in `verifiable-query explain VER101`, `explain VER102` and `verifiable-query fix`.

### VER103

**`SOLVER COULD NOT DECIDE`. Error.**

Z3 returned `unknown` or ran out of its budget. The contract may be true, but it was not proved, so the build fails. The message names the method, the obligation kind, the contract and its line.

**Fix:**

- split the obligation: move part of the logic to a helper with its own contract;
- add loop invariants or a [lemma](../guides/totals-and-lemmas.md#lemmas);
- avoid non-linear arithmetic (a product of two variables) and heavy `double` arithmetic where you can;
- raise the budget ([Solver budget](msbuild.md#solver-budget));
- for an obligation that a string must fit the longest .NET string, bound the lengths it is built from with `Spec.Requires` ([Length limits](../guides/strings.md#length-limits)). Raising the budget does not help there.

More help: [Troubleshooting](../troubleshooting.md#the-solver-cannot-decide-ver103).

### VER104

**`Z3 SOLVER NOT FOUND`. Error.**

Z3 is missing, so no proof was checked. Unchecked code must not pass as verified.

**Fix:** reference `Verifiable.NET` (which includes `Verifiable.Z3`), run `verifiable-query tools install z3`, or set `VERIFIABLE_Z3_PATH`. To build without proofs on purpose, set `<VerifiableAllowMissingZ3>true</VerifiableAllowMissingZ3>`; it is then a warning. See [CI](../guides/ci.md#getting-z3-onto-the-machine).

### VER105

**`CONTRADICTORY PREMISES`. Error.**

A proof rests on assumptions that can never all hold. Z3 would "prove" any contract there, so the proof would mean nothing.

Reported:

- **At a method**, when no input satisfies all its assumptions (`Spec.Requires`, `[Invariant]`, `[TypeAlias<T>]`, callee guarantees, ...). The message lists the ones that clash, with their clause IDs. This includes a method with nothing else to prove (only `Spec.Requires`, a `void` method) and one whose body is a `Spec.Hole`: preconditions that the parameter types' rules exclude mean the method can never be called.
- **At a type**, when no value satisfies all its own rules (`IsValid`, its `[Invariant]` members, and the rules of its fields' types), even if no method uses it.
  - A method that takes such a type is not reported again when the type is `[Verifiable]` (every `[TypeAlias<T>]` type is).
  - A type that holds a field whose type admits no value is not reported again only when that field type is `[Verifiable]`. Otherwise it reports too, since a report at an unverified type could be suppressed unseen.
- **At a call**, when the callee's `Spec.Ensures` (or `[PureAxiom]`) cannot hold there although the call is reachable. Every goal after it on that path would be vacuous. The guarantee is checked against everything assumed on its path, including facts the prover states later in the method. It is checked even when the whole-method check is undecided (`VER106`).

Not reported: dead branches and unreachable calls.

Only the `Spec.Requires` calls in the leading contract block are entry preconditions. One inside a branch is `VER101` and is not assumed.

**Fix:** correct the conflicting rule the message names.

### VER106

**`VACUITY CHECK UNDECIDED`. Error.**

Z3 could not decide, within its fixed work budget, whether a method's assumptions (or a callee guarantee at one of its calls) can hold. Its proofs may be vacuous, so the build fails. Reported once per method, or at a type when Z3 cannot decide whether any value satisfies its rules.

**Fix:** simplify the contracts the method relies on (non-linear arithmetic, quantifiers), or split it into helpers with their own contracts.

### VER107

**`PROOF CHECK WEAKENED`. Error; a warning with `<VerifiableAllowWeakenedProofs>true</VerifiableAllowWeakenedProofs>`.**

A setting lowers a proof check (`VER101`–`VER106`) or any other Verifiable error below an error, so unproved code would build.

- **Watched IDs:** every diagnostic whose default severity is error. That covers the gatekeeper rules, migrations, the clause and lock errors, holes, `VER410`, and the generator and effects errors. The list is read from the descriptors, so new error IDs are covered.
- **Not watched:** warnings by design (`VER211`, `VER403`, `VER411`) and suggestions (`VER212`, `VER301`, `VER302`). Those are yours to tune.
- **Settings that count:** `<NoWarn>` / `-nowarn`; a ruleset; `dotnet_diagnostic.<ID>.severity`, or a category or all-analyzer severity, in `.editorconfig` / `.globalconfig`; `#pragma warning disable`; `[SuppressMessage]` / `[assembly: SuppressMessage]`; and a non-empty `<VerifiableScope>`.
- **Not reported:** the scope of `verifiable-query check --target` / `--clause`; `VER104` as a warning under `VerifiableAllowMissingZ3`; `<WarningsNotAsErrors>`.

Reported once per setting: at the pragma or attribute, or with no location for project-wide settings. The message names the setting and how to undo it. Only checked in projects with `[Verifiable]` code and, for file-level settings, in files that declare it.

**Fix:** remove the setting. Use `[Unverifiable]` to leave code out of verification on purpose.

Limits are listed in [CI: Weakened checks](../guides/ci.md#weakened-checks-ver107).

### VER108

**Contract metadata is written by hand. Error.**

Other assemblies believe a library's `[VerifiableContractMetadata]` entries: its members' contracts, and which members its build checked (see [Code the library checked](../guides/cross-assembly.md)). Only the Verifiable generators write them. One written in source is reported here. So is any file in the source at the output path of a Verifiable generator (`<assembly>/Verifiable.Generators/Verifiable.Generators.<generator>/...` or `.../Verifiable.Analyzers/Verifiable.Analyzers.<generator>/...`), with or without a stamp: a generator never sees another generator's output, so such a file was written by hand, or by a generator that happens to choose such a path. The build then records none of its members as checked and writes a withheld `CheckedBuild` entry in place of the positive one, and other assemblies believe nothing it records, even if this error is suppressed.

It is also reported for any file in the source at the output path of the .NET Regex generator: the prover models a `[GeneratedRegex]` member without reading a body in that file (#330). No `VER108` report can be configured away or suppressed.

It is also reported for an assembly built under the name `Verifiable.Contracts`. The analyzers give the contracts library's `Spec`, `Result`, `Unit` and attributes their meaning by that assembly's name, so that assembly's own types would pass for them. Its build writes a withheld `CheckedBuild` entry too.

It is also reported for a `[TypeAlias]` or `[Refined]` struct with a part that another source generator added (#339). The Verifiable generator that completes the struct sees only the project's source. It decides from that source whether its generated members run any code but their own, and it records them for other assemblies. A part it did not see could add a field or an initializer that runs inside those members. An alias nested in another alias is not reported: the inner alias's generated file declares the outer one only as a wrapper around it (#348).

It is also reported for any member whose entries the metadata generator wrote are not the ones the whole compilation gives (#348). That generator sees only the project's source; another source generator's output can add a field or a constructor to a type, or a constant, a nested type, a type in a nearer namespace or a constructor overload that changes what a name or a call in the project's code binds to. The analyzer recomputes the entries with that output and reports each member whose entries differ. A part that only adds members the project's code does not use (what `[GeneratedRegex]` or `[LoggerMessage]` add) changes no entry and is not reported.

It is also reported for any file at a Verifiable generator's output path that is not exactly what that generator writes for the whole compilation (#354, #355). The analyzer runs the Verifiable generators again, from their own code, on the project's source plus every other generator's output, and compares each file with the one the build has. A file differs when another generator's output changes what the generated code means: a better constructor overload for a `[MapTo]` projection, a constant that the contracts an `[EffectiveFrom]` dispatcher repeats bind to, a part of a `[TypeAlias]` struct. A file no Verifiable generator writes, or one whose path has an extra part (another generator gave it a hint name with `/` in it, so that its path ends like a Verifiable one), was written by another generator at a path that looks like theirs; its stamp proves nothing, since anyone can compute it. A file of `VerifiedBuildGenerator` must hold just its one `CheckedBuild` entry. The metadata generator's file must be exactly what that generator writes, on the whole compilation, for the members it names, so an entry it did not write (with a space before it, over two lines) fails the build; it leaves out members only other generators declare, which it never saw. Two files at one generated path are reported too: another generator with the same assembly and type names as a Verifiable one writes to the same path.

**Fix:** remove the attribute, move or rename the file, or rename the assembly. The generators write the entries from the code's own contracts. For a constrained struct, declare it whole in the project's own source. For an entry or a file another generator's output changes, stop that generator from adding to the type or from declaring names the project's `[Verifiable]` code uses. Remove a generator that writes files at the Verifiable generators' paths. The Verifiable analyzers and generators must come from the same version (the `Verifiable.NET` package keeps them together): the analyzers compare the generators' files with their own copy of the generators' code.

### VER109

**This build is not recorded as checked. Warning.**

The library's own build wrote a withheld `CheckedBuild` entry (`withheld:<reason>`), so no project that uses it believes anything its metadata says about its members: each use is `VER101` ("not recorded as checked") there, and nothing in this build said so before (#306). The message names the reason and, where it can, the setting, diagnostic ID or file responsible:

- `diagnostics-weakened`: a Verifiable diagnostic is lowered or switched off anywhere in the project, by `<NoWarn>`, a ruleset, an `.editorconfig` or `.globalconfig` severity, a `#pragma warning disable` or a `[SuppressMessage]`. Unlike `VER107`, this looks at every file, also vendored or generated ones with no `[Verifiable]` code. The message names the first one found (with its file and line, when it has one) and how many more there are.
- `analyzers-skipped`, `proofs-weakened`, `caller-assumptions`, `module-initializer`, `hidden-property:<name>`: the build property or the method that does it.
- `file-at-generator-path`, `hand-written-metadata`, `contracts-assembly-name`: also `VER108`.

It is a warning, so it breaks no build, and it is not reported by a design-time (IDE) build, which ships nothing. A normal checked build does not report it.

**Fix:** remove what the message names. A library that is not meant to be checked can set `<NoWarn>VER109</NoWarn>`; its callers still get `VER101`.

### VER110

**A Verifiable diagnostic is suppressed. Error.**

A Verifiable error is switched off or lowered somewhere in the compilation (#358). The message names the first one found. It looks at every file, including files that another source generator added, and at the whole project's settings: `[SuppressMessage]` and `[assembly: SuppressMessage]`, `#pragma warning disable`, `<NoWarn>`, `.editorconfig` and `.globalconfig` severities, and a ruleset. `<WarningsNotAsErrors>` cannot lower an error, so it is not a route. A `DiagnosticSuppressor` cannot hide a Verifiable error either (Roslyn does not let one suppress an error; a test checks it). It is reported only in a project that uses `Verifiable.Contracts`.

Why it exists: `VerifiedBuildGenerator` cannot see other generators' output, so it cannot tell that a generated `[assembly: SuppressMessage("V", "VER102")]` hides the errors. The analyzers see the whole compilation. This error fails the build, so no assembly ships with a positive `CheckedBuild` entry from it.

`VER110` is tagged `NotConfigurable` and `Compiler`: `<NoWarn>`, severity settings, `#pragma`, `[SuppressMessage]` (on any declaration, a local function or a lambda included) and diagnostic suppressors cannot hide it. To leave code out of verification, mark it `[Unverifiable]`.

A bare `#pragma warning disable` (no IDs) counts in every file that is not generated, because some errors (`VER008`, `VER006`) are reported in code that is not proved. In a generated file it counts only when the file holds proved code or calls, constructs or names proved code; the Regex generator's files do not.

A suppression found in the project's own source also makes `VER109` say `withheld:diagnostics-weakened`. A suppression added by another generator is found only by this error.

**Fix:** remove the suppression the message names. Keep the generator from adding it.

## Migrations: `VER112`–`VER114`

See [Proved migrations](../guides/changing-rules.md#proved-migrations-migration).

### VER112

**Migration cannot be proved total. Error.**

A `[Migration]` must be static, in `[Verifiable]` code, return the new type itself (not nullable, not `Result`), and assume nothing but the old types' rules. A `Spec.Requires`, `Spec.RequiresWhen` or `[NonDefault]` parameter is refused: old values outside it would have no proved mapping.

**Fix:** handle every old value in the mapping.

### VER113

**Migration drops a field without naming it. Error.**

A stored field of an old type is neither read nor listed in `Drops`. Reads inside contracts or `nameof` do not count. Passing the whole old value to a helper counts only the fields that helper reads (a non-virtual method with a body in the same project). Any other use of the whole value counts as reading none.

**Fix:** map the field, or name it: `[Migration(Drops = new[] { "Notes" })]`.

### VER114

**Migration `Drops` list is wrong. Error.**

A `Drops` entry names a field that does not exist, or that the mapping reads.

**Fix:** remove the entry, or fix its name (`parameter.Field` when the migration merges several types).

## Generators: `VER201`–`VER212`

### VER201

**`INVALID CONSTRAINED TYPE`. Error.**

A type with `[TypeAlias<T>]` or `[Refined<T>]` is not a `readonly partial record struct`.

**Fix:** declare it as `public readonly partial record struct Name { public static bool IsValid(T value) => ...; }`.

### VER202

**`MISSING ISVALID PREDICATE`. Error.**

A constrained type has no `public static bool IsValid(T value)`.

**Fix:** add it, returning the rule as a pure expression.

### VER203

**`INVALID MAPTO PROJECTION`. Error.**

A `[MapTo]` declaration is malformed, has no matching source member for a target field or parameter, or would need narrowing or validation.

**Fix:** give each target member a matching source member. For `[TypeAlias<T>]` targets use an `[InboundPort]`. See [Domain types](../guides/domain-types.md).

### VER204

**Value table gap. Error.**

A `[ValueTable]` leaves a day with no value: a row's `To` is more than one day before the next row's start. The message names the dates.

**Fix:** make each `To` the day before the next start, or leave `To` out.

### VER205

**Value table overlap. Error.**

Two rows cover the same day: a row's `To` is on or after the next row's start, or two rows start on the same date.

**Fix:** shorten one range.

### VER206

**Invalid value table. Error.**

The table cannot be read: it is not on a non-nested `static partial class`; a date is not `yyyy-MM-dd`; a `To` is before its start; the rows give different value types; a value does not fit the type; or the type is not `int`, `long`, `decimal`, `double`, `bool` or `string`.

**Fix:** correct the row. Use `[ValueTable<decimal>]` for `decimal`.

### VER207

**Invalid dated rule. Error.**

The `[EffectiveFrom]` versions of a rule cannot be dispatched: no `Rule = "Name"`; not in a `static partial class`; a date that is not `yyyy-MM-dd`; two versions on the same date; versions with different signatures; generic versions; `ref` / `in` / `out` parameters; or a version contract that reads a local variable.

**Fix:** give each version a distinct date and the same signature, set `Rule = "Name"`, and put them in a static partial class.

### VER208

**Invalid effects declaration. Error.**

An `[Effects]` interface is not a non-nested partial interface, or an effect is not a `void`, `Task` or `ValueTask` non-generic instance method, without `ref` / `out`, with at most one optional trailing `CancellationToken`, a distinct name and no body.

**Fix:** correct the declaration. See [Effects](../guides/inbound-ports.md#effects-for-the-outer-shell-effects).

### VER209

**Type derives from a closed effects union. Error.**

A type in the project derives from a generated effects union. The shell's `Handle` would not know it, and the union's copy constructor throws for it.

**Fix:** add an effect to the `[Effects]` interface instead. The generator makes its case.

### VER210

**Port parameter cannot be carried. Error.**

An `[InboundPort]` method takes a parameter that a port cannot carry: it would lose part of the input, or pass it on unchecked. This rule does not see every such case; see the [limits](../guides/inbound-ports.md#supported-wire-types). The message names the part, such as `p.Rows[]`, and what to write instead. No port is written for that method.

| The part is | Write |
| --- | --- |
| An array | `ImmutableArray<T>` |
| `List<T>`, `IEnumerable<T>` and the like, `Dictionary<K, V>`, `HashSet<T>` | `ImmutableList<T>`, `ImmutableDictionary<K, V>`, `ImmutableHashSet<T>` |
| `object`, `dynamic`, a pointer, a type parameter | A concrete type |
| An interface, a delegate, an abstract class, a tuple, another .NET type | A record of your own, or a closed record union |
| A public value that the raw form [has no place for](../guides/inbound-ports.md#supported-wire-types) | As the message says: a `{ get; init; }` property, a constructor parameter, or a computed `=>` member |
| `SortedSet<T>`, `SortedDictionary<K, V>` | `ImmutableSortedSet<T>`, `ImmutableSortedDictionary<K, V>` |
| A `ref` or `out` parameter | The value itself, and return the new one |

**Fix:** as the message says. See [Supported wire types](../guides/inbound-ports.md#supported-wire-types).

### VER211

**`PRECONDITION NOT EXPORTED`, `TYPE RULE NOT EXPORTED`, `PROPERTY NOT EXPORTED`. Warning.**

A precondition of a member other assemblies can call, a type rule of a type they can construct, or a computed property's value cannot be written into the contract metadata. The calls, constructions or reads from other assemblies that need it are refused with `VER006` either way.

**Fix:** make every helper the contract uses public (or internal with `[InternalsVisibleTo]`), or write the condition inline. For a property accessor (an indexer's too), a method with `ref` / `out` parameters, or a constructor with `ref` / `in` / `out` parameters, put the precondition on a plain public `[Verifiable]` method. See [Cross-assembly contracts](../guides/cross-assembly.md#contracts-that-cannot-be-exported).

### VER212

**`POSTCONDITION NOT EXPORTED`, `TYPE RULE NOT EXPORTED`. Info.**

A postcondition, or a rule of a type other assemblies cannot construct, cannot be exported. Callers in other assemblies cannot rely on it. Nothing else changes.

**Fix:** as for `VER211`, if other assemblies need the fact.

## Contract quality: `VER301`, `VER302`

Both are suggestions. Their severity can be set in `.editorconfig`.

### VER301

**`COMPLEX CONTRACT`. Info.**

A `Spec.Requires` or `Spec.Ensures` packs more than 3 top-level `&&` clauses, or uses nested ternaries. Set the limit with `<VerifiableMaxSpecClauses>` or `verifiable.max_spec_clauses` in `.editorconfig`.

**Fix:** split it into several `Spec` calls. A code fix does this. Each call then gets its own `because` text and its own failure report.

### VER302

**`MISSING CONTRACT EXPLANATION`. Info.**

A `Spec.Requires` or `Spec.Ensures` in `[Verifiable]` code has no `because` text, or a blank one.

**Fix:** add a plain-English `because` argument.

## Traceability: `VER401`–`VER411`

See [Spec traceability](../guides/spec-traceability.md).

### VER401

**Unknown clause. Error.** Only with a manifest.

A contract or type names a clause ID that is not in `verifiable.clauses.json`.

**Fix:** correct the ID, or add the clause to the manifest.

### VER402

**Uncovered clause. Error.** Only with a manifest.

A clause in the manifest has no proved contract, type alias, refinement, invariant or `[Clause]` in this project. Reported at the clause's entry in the manifest.

**Fix:** add `clause: "C..."` to the contract or type that implements it, put `[Clause("C...")]` on the record that carries it, or remove the clause from the manifest.

### VER403

**Missing clause ID. Warning.** Only with a manifest.

A `Requires`, `Ensures` or constrained type in `[Verifiable]` scope has no clause ID. One warning per construct. `Spec.LoopInvariant`, `Spec.Decreases` and `Spec.Technical` contracts are not reported.

**Fix:** add the clause ID. If no spec sentence asks for the contract, mark it `clause: Spec.Technical`.

### VER404

**Invalid clause. Error.** Reported even without a manifest.

- A `clause` is not a constant string, or is empty or contains whitespace.
- `Spec.Hole(Spec.Technical)` or `[Clause(Spec.Technical)]`.
- The manifest is malformed: bad JSON, or an empty, whitespace or duplicate ID.

**Fix:** use a literal or `const` for the ID. Write the manifest as `{"clauses":[{"id":"C1","text":"..."}]}`.

### VER405

**Locked contract changed. Error.**

A member listed in `verifiable.lock.json` has a contract whose hash differs from the lock. The change may be in its leading `Spec.*` block, parameters, return type or constraint attributes; in an attribute that changes whether or how it is checked; or in a helper body, constant, enum or type rule the contract reaches. The message names the member and clause and shows both hashes.

**Fix:** if the change is intended, review it and refresh the lock with `verifiable-query lock <project>`. Otherwise restore the contract. `verifiable-query lock --check` lists every changed member.

### VER406

**Locked member missing. Error.**

A lock entry names a member that no longer exists (renamed, moved or deleted). Reported at the entry in the lock file.

**Fix:** restore the member, or refresh the lock once the removal is approved.

### VER407

**Invalid contract lock. Error.**

`verifiable.lock.json` is malformed (bad JSON, wrong or missing `version`, a duplicate symbol, a bad hash), is a format 1 or 2 lock, or is one of several lock files (reported at each; none is used).

**Fix:** regenerate it with `verifiable-query lock <project>`. For an older format, review the locked contracts first and rewrite the whole file, without `--symbols`. Do not edit hashes by hand.

### VER408

**`HOLE`. Error, in Debug and Release.**

A `Spec.Hole` marks a body that is not written yet. One error per hole, at the call, naming the method and the clause. The method is never proved.

**Fix:** write the body so it meets the contracts, then remove the `Spec.Hole` call. `verifiable-query holes` lists each hole.

### VER410

**`CONTRACT ALLOWS MORE THAN ONE RESULT`. Error. Only with `<VerifiableRequireOneAnswer>true</VerifiableRequireOneAnswer>`.**

For a `[Verifiable]` method with a `Spec.Ensures`, Z3 found an input where two different results both meet the contract. A body that passes the proof may not be the one intended. The message gives the input and the two results.

**Fix:** strengthen the `Spec.Ensures` until one result is possible, or mark the method `[AnyValidResult("why")]` when several answers are really acceptable.

### VER411

**`COULD NOT TELL IF THE CONTRACT FIXES ONE RESULT`. Warning. Only with `VerifiableRequireOneAnswer`.**

Z3 could not decide, the result type cannot be compared, or the result holds a collection so the difference found may not be real.

**Fix:** simplify the contract or split the method, or state the result more exactly (for a collection, give its length and elements).
