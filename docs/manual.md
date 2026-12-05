# Verifiable.NET User Manual

This manual is organized around the concrete problems you run into while building reliable C# applications, with plain-English recipes you can copy straight into your project. It is the reference for every attribute, diagnostic and `verifiable-query` command. The agent workflow (context packs, scoped checks, MCP, dated rules, migrations, effects) is described in [`docs/agents.md`](agents.md); this manual links to it where it matters.

---

## Getting started

### Install

Add one package to the project that holds your domain code:

```bash
dotnet add package Verifiable.NET
```

`Verifiable.NET` brings the contracts library, the source generators, the analyzers, the code fixes, and `Verifiable.Z3`, which ships Z3 for `win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, `osx-x64` and `osx-arm64`. Projects can target .NET 8, 9, 10 or 11. Then mark code `[Verifiable]` (or put `[assembly: Verifiable]` in one file) and build: every proof runs inside `dotnet build`.

Install the command-line tool `verifiable-query` ([section 9](#9-asking-formal-questions-verifiablequery--verifiable-query)) with `dotnet tool install -g Verifiable.Query`, or run it from a checkout with `dotnet run --project src/Verifiable.Query -c Release -- <command> ...`. To try a build that is not on NuGet.org yet, download its `Verifiable.Query.<version>.nupkg` from the GitHub release into a folder and add `--add-source <folder> --version <version>`.

### What the build checks by default

`[Verifiable]` code is sound by default: nothing passes as proved unless it was. In particular:

- **Integer and `decimal` overflow is checked.** A possible overflow is `VER102`. Bound the inputs with `Spec.Requires`. Integer arithmetic may wrap where you say so, with `unchecked(...)` or `[UncheckedArithmetic]`; `decimal` always throws on overflow, so it is always checked (see [Integer overflow](#integer-overflow)).
- **A missing Z3 fails the build** (`VER104`).
- **Weakening any Verifiable error is itself an error** (`VER107`): a `<NoWarn>`, `#pragma warning disable`, `[SuppressMessage]` or `.editorconfig` severity that lowers it, or a `<VerifiableScope>` that proves only some methods.
- **Contracts that can never be met are rejected** (`VER105`), including methods with only `Spec.Requires`, `Spec.Hole` bodies, and types whose own rules admit no value.
- **Files that look generated are analysed.** Only the Verifiable generators' own output is exempt (see [Generated code](#7-choosing-where-verification-applies-scopes)).
- **Calls into other assemblies fail closed.** If a library cannot export a precondition, verified callers in other assemblies are refused (`VER006`), and the library gets `VER211` (see Cross-assembly verification in [section 3](#3-proving-method-behavior-for-all-inputs-spec)).
- **Every `while`, `do` and `for` loop, and every recursive method, needs a termination measure** (`Spec.Decreases`), or it is `VER101`.

### Bring your own Z3

If build agents already provide Z3, reference `Verifiable.Contracts`,
`Verifiable.Analyzers`, `Verifiable.Generators`, and `Verifiable.CodeFixes` at
matching versions instead of `Verifiable.NET`. Use the component `.nupkg` files
from the GitHub release assets (or pack this checkout) in your own feed.
The component packages do not
require `Verifiable.Z3`. Put `z3` on `PATH`, set `VERIFIABLE_Z3_PATH`, or pass
`-p:VerifiableZ3Path=/absolute/path/to/z3`. The analyzer package exposes
`VerifiableZ3Path`, `VerifiableAgent`, `VerifiableAllowMissingZ3` and
`VerifiableAllowWeakenedProofs` to the compiler; no hand-written `CompilerVisibleProperty` entries are needed.

Z3 is looked for in this order: `VERIFIABLE_Z3_PATH`, the `VerifiableZ3Path` property (the `Verifiable.Z3` package sets it), `.tools/z3/` in the source folder or up to six folders above it, `~/.verifiable/z3/` (where `scripts/install-z3.sh`, `scripts/install-z3.ps1` and `verifiable-query tools install` put it), then `PATH`.

If Z3 cannot be found, `VER104` stops the build, because nothing was proved.
To build without proofs on purpose (for example on a machine that only packs),
set `<VerifiableAllowMissingZ3>true</VerifiableAllowMissingZ3>`. `VER104` then
stays a warning, even under `TreatWarningsAsErrors` or `-warnaserror`.

### Weakened checks (`VER107`)

Anything that lowers a proof check or
another Verifiable error, such as a hole or a changed locked contract (a
`<NoWarn>`, a `#pragma warning disable`, a `[SuppressMessage]`, an `.editorconfig`
severity) is reported by `VER107`, and that report is a build **error**. Lowering `VER107` itself (to a warning, too) is reported the same way. So is
`<VerifiableScope>`, which proves only the methods it names and lets the rest build
unproved; to prove a few methods while you work, use `verifiable-query check --target`
or `--clause` instead, which narrows that one query and is not reported. A project
that has to weaken a check on purpose, for example while migrating, sets
`<VerifiableAllowWeakenedProofs>true</VerifiableAllowWeakenedProofs>`. `VER107` then
stays a warning, even under `TreatWarningsAsErrors` or `-warnaserror`, so each
weakening is still listed in the build output.

### Build properties

| Property | Effect |
| --- | --- |
| `VerifiableZ3Path` | Path to the Z3 executable. |
| `VerifiableAllowMissingZ3` | `true`: a missing Z3 is a `VER104` warning, not an error. |
| `VerifiableAllowWeakenedProofs` | `true`: `VER107` is a warning, not an error. |
| `VerifiableAgent` | `true` or `1`: the same machine-readable output as `VERIFIABLE_AGENT=1`. |
| `VerifiableRequireOneAnswer` | `true`: run the one-answer check in the build (`VER410`, `VER411`; [section 14](#14-one-answer-check-anyvalidresult-verifiablerequireoneanswer)). |
| `VerifiableClosedEnums` | `true`: non-`[Flags]` enums only take their declared members. |
| `VerifiableNonDefaultImmutableArrays` | `true`: assume `ImmutableArray<T>` values are never `default`, and check that none is passed or returned. |
| `VerifiableMaxSpecClauses` | How many top-level `&&` clauses a contract may have before `VER301` (default 3). |
| `VerifiableZ3TimeoutMs` | Per-obligation Z3 timeout in milliseconds (default 2500, at most 600000). A timeout is `VER103`. A query Z3 leaves undecided gets one more try (half the timeout, at least 500 ms) with a preprocessing tactic, which decides some of them. One that converts between integers and bit-vectors (a collection size under `[CheckedArithmetic]`) first gets a try of the same length with Z3's int-blasting bit-vector solver (`smt.bv.solver 2`). |
| `VerifiableIdeLiveProving` | Set to `cache-only` so IDE design-time builds (`DesignTimeBuild=true`) answer proof checks strictly from the memory/disk cache without spawning Z3 on cache misses. Ignored during real builds so full builds always verify completely. |
| `VerifiableScope` | `Type` or `Type.Method` names (`;`- or `,`-separated): prove only these. Every other `[Verifiable]` method builds unproved, so a set scope is reported as `VER107`. Leave it unset; use `verifiable-query check --target` to narrow a check instead. |
| `VerifiableRuntimeBoundaryChecks` | `true`: keep the `Spec.Requires` and `Spec.RequiresWhen` calls in the compiled code (the build defines `VERIFIABLE_RUNTIME_CHECKS`), so each precondition is checked where its method starts, and a call that breaks one throws `PreconditionViolationException` (an `ArgumentException` that names the `because` text and the clause). Verified callers are proved to meet every precondition, so only code that is not verified can trip it: the shell, another assembly, reflection. Off (the default) the compiler removes the calls, so the output is the same bytes as before and costs nothing. See [Runtime boundary checks](#runtime-boundary-checks). |

### Runtime boundary checks

A proof covers verified callers only. A caller that is not verified (the imperative shell, a controller, another assembly, a test, reflection) can still pass input a precondition rules out, and the verified method then runs on an assumption that is false. `<VerifiableRuntimeBoundaryChecks>true</VerifiableRuntimeBoundaryChecks>` turns each `Spec.Requires` and `Spec.RequiresWhen` into a run-time check at the start of its method, so such a bug fails at the boundary with `PreconditionViolationException` instead of corrupting state further in. It checks every method that states a precondition, public or not, and nothing else.

What it does not check (yet): the facts a method assumes without a `Spec.Requires`, that a non-nullable reference parameter is not `null`, that a `[NonDefault]` array is not `default`, and that a record passed in, or built by `new` or `with` in code that is not verified, meets its `[Invariant]`. A source generator cannot add code to a method body it did not write, or to the constructor and `with` of a record. To check one of these at run time, state it: `Spec.Requires(order is not null)`, `Spec.Requires(!items.IsDefault)`, `Spec.Requires(account.IsValid)`, or build such values through an `[InboundPort]` gate.

---

## 1. Making invalid values unrepresentable (`[TypeAlias<T>]`)

**Problem:** Primitive types like `int`, `decimal`, `string`, and `Guid` let bad data (`0`, `-5m`, empty strings, `Guid.Empty`) walk through your entire system until something crashes later.

**Solution:** Declare a one-line `readonly partial record struct` with `[TypeAlias<T>]` (or `[Refined<T>]`), a single predicate expression `IsValid`, and a plain-English reason explaining *why* the rule exists:

```csharp
using Verifiable.Contracts;

[TypeAlias<int>("Todo IDs start at 1 so zero never aliases an uninitialized record.")]
public readonly partial record struct TodoId
{
    public static bool IsValid(int value) => value >= 1;
}

[TypeAlias<string>("Titles must be 1–200 characters so blank items never enter the board.")]
public readonly partial record struct TodoTitle
{
    public static bool IsValid(string value) => value is { Length: >= 1 and <= 200 };
}
```

### What gets generated for you

For each constrained type, `Verifiable.Generators` creates:

- Primary constructor `(TUnderlying Value)`, which checks `IsValid` and throws `ArgumentOutOfRangeException` like `From`, and `IComparable<T>`. `Value` has a private `init`, so `with { Value = ... }` can be written only inside the type; elsewhere use `From`. Only `default` makes a value that skipped `IsValid` (`VER003` in `[Verifiable]` code)
- Implicit widening back to `TUnderlying` (`int raw = todoId;`) so existing math and formatting stay ergonomic
- Relational operators (`<`, `<=`, `>`, `>=`) for numeric types and `.Length` / `ToString()` for `string`
- Checked `From(value)` (adds `Spec.Requires(IsValid(value), description)` for Z3 and throws `ArgumentOutOfRangeException` with your description on invalid runtime input)
- Safe `TryFrom(value, out result)`, `TryFrom(value) -> MarshalResult<T>` and `TryMarshal(value, fieldName = "value") -> MarshalResult<T>` (the `[InboundPort]` gates use it, with the field name in the violation)
- The generated members are not analysed. `From`, the conversion and comparison operators and `ReadUnchecked` are `[PureAxiom]`, so verified code uses them through their contracts
- Validating `<Name>JsonConverter` (handles JSON values and dictionary keys, throwing `JsonException` with your description if invalid wire data arrives)
- For `0 <= value < N` bounds predicates (`int`): `UpperBoundExclusive` and `ReadUnchecked<T>(ReadOnlySpan<T>)`

> **Tip:** Both `[TypeAlias<T>("...")]` and `[Refined<T>("...")]` are supported and generate identical runtime code; `[TypeAlias<T>]` is recommended for clarity.

---

## 2. Grouping multi-field business rules (`[Invariant]`)

**Problem:** Individual fields can all look valid on their own (`ActiveCount = 5`, `Items = empty`), yet together they violate a rule of your domain model.

**Solution:** Put `[Invariant("why")]` on any parameterless `bool` method or computed property on your immutable record or struct:

```csharp
[Verifiable]
public readonly record struct LedgerState(
    ImmutableDictionary<AccountId, Account> Accounts,
    ImmutableList<PostedJournalEntry> Journal,
    JournalEntryId NextEntryId,
    NonNegativeDecimal TotalDebits,
    NonNegativeDecimal TotalCredits)
{
    [Invariant("Across the entire ledger, total debits must always equal total credits.")]
    public bool IsBalanced() => TotalDebits == TotalCredits;
}
```

Both Z3 (at compile time) and generated `[InboundPort]` gates (at runtime) automatically verify every `[Invariant]` on return values and incoming payloads.

---

## 3. Proving method behavior for all inputs (`Spec.*`)

**Cross-assembly verification:** When a library is compiled with `Verifiable.Generators`, `ContractMetadataGenerator` automatically exports canonical `[assembly: VerifiableContractMetadata(...)]` metadata for externally accessible `[Verifiable]` / `[Ghost]` helpers, `Spec.Requires` / `Spec.Ensures` contracts, `[Invariant]` members, `[TypeAlias<T>]` predicates, and `[MapTo]` projections. Members that other Verifiable generators write export their contracts in the same form: a `[ValueTable]` class's `For(DateOnly)` lookup and an `[EffectiveFrom]` rule's dispatcher, so a caller in another assembly must meet the date and version preconditions and may rely on the version's postconditions. Referencing compilations bind and verify these contracts across assembly boundaries with Z3 automatically. Members of assemblies built without `Verifiable.Generators` have no exported contract, so verified code cannot rely on them: a call is refused (`VER006`), and a helper whose body cannot be seen is not expanded inside a contract (`VER101`).

**Contracts that cannot be exported fail closed.** A contract is exported as a self-contained C# expression, so it can only use what other assemblies can see. When a precondition (`Spec.Requires` or `Spec.RequiresWhen`) of a member other assemblies can call cannot be exported, it is not left out: the library build reports `VER211` (a warning) at the precondition, saying why, and the metadata gets a marker in its place. A verified caller in another assembly is then refused with `VER006`, naming the member and the reason, instead of being proved against a weaker contract. Callers in the library's own assembly are not affected. A precondition cannot be exported when it uses a private helper, or an internal one without `[InternalsVisibleTo]`; a private constant whose value cannot be written out (such as `double.NaN`); a member another source generator writes (a `[ValueTable]` class's `For`, for example: generators do not see each other's output); when a constructor's precondition reads the object being built; or when the member has `ref`/`in`/`out` parameters or a `ref` return, whose contracts are not exported at all. Operators, conversions, generic methods and the members, constructors and type rules of generic types are exported since #203: the calling analyzer compiles each contract as a stub generic over the same type parameters (with their constraints) and expands it for the call's type arguments; a member one of whose type parameters has the name of a containing type's is not exported. Constructor preconditions are exported and checked at `new` in the calling assembly, like a method's, and at a base call (`: base(...)`, or a primary constructor's `record D() : Base(0)`). Constructor postconditions are exported too, and assumed there about the object built. Preconditions on property accessors (`get`, `set`, `init`) are not exported: reading or setting such a property from another assembly is refused, for a static property too (before #152 a static property's accessor preconditions were left out of the metadata, so other assemblies read it unchecked). They are not checked inside the library either: a read through a getter with preconditions, and an assignment (an object or `with` initializer, too) through an `init`/`set` accessor with preconditions, are `VER101`; put such a check on a constructor or method. Assigning a property that is not a stored field (an `init` or `set` with a body) is `VER101` too, as the model does not follow accessor code. The fix is to make the helper public (or internal with `[InternalsVisibleTo]` for the calling assembly) or to write the condition inline; for an accessor, call it only inside its own assembly, or through a plain public `[Verifiable]` method with the same preconditions. The same refusal applies when an exported precondition does not compile in the calling compilation (it names something the caller cannot see). A postcondition (`Spec.Ensures`) that cannot be exported is only dropped, which just means callers in other assemblies cannot rely on it: the library build reports `VER212` (info) and calls are not refused. `[PureAxiom]` members export their `Spec.Requires` and `Spec.Ensures` too (never their body).

Type rules follow the same idea. A `[TypeAlias<T>]` `IsValid` or an `[Invariant]` that cannot be exported (it uses a private helper or field, or the `[Invariant]` member itself is private) is marked on the type. Code in another assembly is then refused with `VER006` where it makes a value of the type, or of a type derived from it: `new`, `with`, and a type alias's `From`. The library's methods assume every value they receive keeps the rule, and nothing there could check a new one. Values received from the library can still be passed back, and the rule is simply not assumed there. The library build reports `VER211` at the rule, or `VER212` when other assemblies cannot construct the type at all (no constructor or settable member they can reach), since for them the rule is only a fact they may not rely on. A rule that is missing from the metadata, or does not compile in the caller, is treated the same way. When `IsValid` is exported, a type alias's `From(value)` in another assembly is checked against it. A computed property of a `[Verifiable]` type whose value cannot be exported (its getter uses a private helper or is not one expression) is marked too, so callers do not take it for a stored field: reading it from another assembly is refused.

**Properties of types from other assemblies.** A property read from another assembly's metadata is a stored field of the model only when the compiler wrote its accessors: an auto-property (`{ get; init; }`, `{ get; set; }`) or a positional record property, recognised by `[CompilerGenerated]` on its getter and setter (the attribute is trusted; writing it by hand on an accessor misleads the prover). A virtual or abstract property is not a field either, since a type derived elsewhere may compute it. Any other property (an expression or block body, a field-backed or `field`-keyword getter, a hand-written setter) runs code the model cannot see. When its assembly is `[Verifiable]` and exported the body, the body is followed; otherwise each read is a fresh value of the property's type that nothing is known about, and two reads are not assumed equal, as the getter may read state the model does not hold. Read it once into a local to reason about one value. Assigning such a property, in an object initializer too, is `VER101` when the type has stored fields. This holds for every library type, `[Verifiable]` or not; framework members with their own models (`string.Length`, collection `Count`/`Length`, `Nullable<T>.Value`, the calendar types) keep them. Before #107 such a property of a type that is not `[Verifiable]` was taken for a field that `new T(3)` left at 0, so `new T(3).Triple == 0` was proved.

**Constructing types from other assemblies.** A constructor of another assembly is a signature only: its body, the member initializers and what the compiler synthesized are IL the analyzer does not read. So `new T(...)` of such a type assumes nothing about the constructor. When the type is in `[Verifiable]` scope in its library, `ContractMetadataGenerator` exports, for each constructor other assemblies can call, what it sets each stored member (field or auto-property) to, as an expression over its parameters (`Construct` entries). It follows positional record parameters, member initializers (an explicit property declaration such as `public int X { get; } = X + 1;` in `record Q(int X)` takes its initializer, not the parameter), `: this(...)` and `: base(...)` calls into the same assembly, and a body of `Spec.*` contracts followed by `member = expression;` assignments (a later assignment may read an earlier member). Anything else in the body (a call statement, a branch, a local, assigning a property with a hand-written setter, passing `this`, or a right-hand side that changes something: `A = x++; B = x;`, `A = (x = 5)`, a `ref` or `out` argument, a call to code that is not `[Verifiable]` or `[PureAxiom]`) makes the whole constructor unknown; an initializer that cannot be exported (it calls a private helper) makes only its own member unknown. In the calling assembly each member takes its exported value, with the value's checks (overflow, division) at the `new`; a member with no exported value, and every member of a type from a library that is not `[Verifiable]` or was built before #114, is a fresh unknown value, new for each construction. Object-initializer assignments (`new T { X = 3 }`) to stored properties still set them, and `new S()` on a struct with no parameterless constructor is all zeros (it runs no code). Framework types with their own models (strings, collections, the calendar types), `[TypeAlias]`/`[Refined]` types and `Verifiable.Contracts` types are unchanged. Before #114, `new I().X == 0` was proved for `class I { public int X { get; init; } = 5; }`, and `new R(3).X == 3` for a record whose constructor sets `X = x + 1`.

Equality on a record or struct of another assembly (`==`, `!=`, `Equals`, also as a field of a tuple or record) runs its `Equals`, which also compares private fields, or may be written by hand. It is modelled as field-by-field equality only when the library exported an `Equality` marker naming exactly the fields visible here: the type is a sealed record (or a record struct) in `[Verifiable]` scope, with no base record, no hand-written `Equals` or `EqualityContract`, and no state other assemblies cannot see (a private field or auto-property, a `field`-keyword property, a field-like event, a captured primary-constructor parameter). Otherwise the comparison is `VER101` (compare the fields instead). `with` on a record class of another assembly runs its copy constructor, which metadata does not show; it is modelled as a field-by-field copy only when the library exported a `Copy` marker (a sealed `[Verifiable]` record with no base record and no hand-written copy constructor), otherwise it is `VER101`. A record struct's `with` is a plain copy and needs no marker. A deconstruction (`var (a, b) = r;`) of such a record runs its `Deconstruct`, which metadata does not mark as the compiler's; it is modelled (each part is the stored property named like the parameter) only when the library exported a `Deconstruct` marker (a sealed record or record struct in `[Verifiable]` scope, with no base record, no hand-written `Deconstruct`, and positional properties others can see), otherwise it is `VER101` (#131). An analyzer from before #114 ignores the new entries (and keeps its old behaviour); this analyzer reading a library built before #114 finds no entries and treats constructions as unknown.

`VER211` is a warning, not an error, because the refusal does not depend on it: lowering or suppressing `VER211` hides a message, not a proof gap, so the suppression audit (`VER107`) does not watch it. Suppressing the caller's `VER006` is watched like any other error. In the metadata a precondition marker is an ordinary `Requires` entry whose expression is `false`, with the reason in a `NotExported` property. An analyzer that does not know `NotExported` therefore cannot prove any call against it (it reports `VER102`), so older analyzers reading new metadata are not more permissive; metadata from older libraries has no markers and is read as before. Each entry of `[UncheckedArithmetic]` code also carries `Arithmetic = "Unchecked"`, so callers read its arithmetic as wrapping, and every entry of a library built with overflow checks on (`<CheckForOverflowUnderflow>`) carries `Arithmetic = "Checked"`; other entries carry nothing and are read in the default mode. An entry of `[UncheckedArithmetic]` code from a library built before #149 has no `Arithmetic`, and it is ambiguous (that library may have been built with overflow checks on), so it fails closed: its precondition refuses calls with `VER006`, its postcondition is not assumed, and its type rule refuses constructions. Rebuild the library to use it. A type rule marker is an `IsValid` or `Invariant` entry keyed on the type (`T:...`), and a property marker is a `Body` entry whose expression compiles nowhere, both with `NotExported`; an older analyzer skips the first and does not mistake the property for a stored field because of the second.

**Problem:** You want to be 100% sure a method maintains invariants, never overflows, and handles every branch—without relying solely on example unit tests.

**Solution:** Write standard C# assertions with `Spec.Requires`, `Spec.Ensures<T>`, `Spec.Ensures`, and `Spec.Result<T>()`. Passing a plain-English `because` message as the second argument documents *the spirit of the rule* and surfaces inside Z3 failure reports:

```csharp
public static LedgerState PostCheckedAssetTransfer(
    LedgerState state,
    AccountId from,
    AccountId to,
    PositiveAmount amount,
    string memo,
    UnixTimestamp now)
{
    Spec.Requires(
        from != to && state.Accounts.ContainsKey(from) && state.Accounts.ContainsKey(to) && state.Accounts[from].Balance >= amount,
        "Transfers require two distinct existing accounts and enough balance in the source account to avoid overdraft.");
    Spec.Ensures<LedgerState>(
        result => result.Accounts.ContainsKey(from) && result.Accounts[from].Balance >= 0m,
        "After the transfer, the source account remains non-negative.");
    Spec.Ensures<LedgerState>(
        result => result.TotalDebits == result.TotalCredits,
        "Total debits still equal total credits across the ledger.");
    // ...
}
```

The contract statements (`Spec.Requires`, `Spec.RequiresWhen`, `Spec.Ensures`, `Spec.EnsuresWhen`, `Spec.LoopInvariant` and `Spec.Decreases`) carry `[Conditional("VERIFIABLE_SPEC")]`. Nothing defines that symbol, so the compiler removes the calls and their arguments from the compiled IL: they cost nothing at run time. The helpers that return a value (`Spec.Implies`, `Spec.ForAll`, `Spec.Exists`, `Spec.Sum`, `Spec.Result<T>()`) are ordinary methods. Inside a contract they are removed with it; called from ordinary code they run. `Spec.Hole` always throws ([Holes](#holes-bodies-not-written-yet)).

**Where preconditions go.** Put `Spec.Requires` / `Spec.RequiresWhen` in the method's *leading contract block*: the top-level statements before the first statement that is not a `Spec.*` call. `Spec.Requires`, `Spec.Ensures` and their `When` forms may come in any order inside it. The same rule holds for constructors and accessors. An expression-bodied member whose whole body is one `Spec.*` call also counts. A `Spec.Requires` anywhere else (inside an `if`, `else`, loop or nested block, after an ordinary statement, or inside a lambda or local function) is a `VER101` error. It is not assumed when the method is proved and not required of callers, so it cannot hide a bug on another path. For a rule that applies only in some cases, write `Spec.RequiresWhen(condition, requirement, because)` at the top, or have callers check the condition with an `if`. The prover, the `[InboundPort]` runtime gate and the cross-assembly contract export all use this rule.

**What a constructor runs is checked.** A constructor's `: base(...)` or `: this(...)` call, and a primary constructor's base call (`record D(int N) : Base(N)`), are calls: their arguments must meet the called constructor's preconditions, with the constructor's own `Spec.Requires` and its parameters' types as premises. Instance field and property initializers are checked the same way, in the primary constructor when there is one (they may read its parameters). Inside a constructor, the object being built is not assumed to keep its type's `[Invariant]` or `IsValid` rules (they are checked where the object is made), and the fields a base or chained constructor stored are not known in the body, unless that constructor's `Spec.Ensures` says what they hold: write a check on the parameters instead (`Spec.Requires(x > 0, ...)` rather than relying on `X` after `: base(x)`), or a postcondition on the called constructor.

**A constructor's postconditions are proved.** `Spec.Ensures(X == x, ...)` and `Spec.EnsuresWhen(guard, ...)` in a constructor are about the object it built: they must hold wherever the body ends (its closing brace or a `return;`), with `this` as the constructor left it and the parameters as they came in. `Spec.Ensures<T>(r => ...)` works too when `T` is the type being built (`r` is the new object); any other `T` is `VER101`. A field is known after the body only when the body stores it: one set by a field initializer, by a base or chained constructor without a matching postcondition, inside a loop, through a `ref`/`out` argument or through a property with an accessor body is not known, so a postcondition about it fails. Once proved, the postconditions hold at `new T(...)` (not with an object initializer, which changes the object afterwards) and after `: this(...)` or `: base(...)` (a base constructor's postcondition that reads a virtual member is not assumed there, as the derived type may override it). They are exported for other assemblies like a method's; one that cannot be exported is reported with `VER212` and dropped. A `void` method's postconditions are checked at its end the same way.

**Static initializers are checked.** A static field or property initializer (`static readonly int K = Inv(0);`) runs in the type's static constructor, so it is checked there like the body of a written static constructor: its calls must meet their callees' preconditions, and its division and overflow are checked. The value of a static readonly field, or of a static auto-property (`static T P { get; }`), is not assumed where it is read, in methods or in another initializer: it is only known to have its type, not its type's `IsValid` or `[Invariant]` rules (its initializer, or `default` when it has none, is not checked against them), so `static readonly int D = 100 / Z;` is refuted even when `Z` is initialized with `1`. Test the value first (`Z > 0 ? 100 / Z : 0`), or use a `const`.

**Where type rules are assumed.** A value's type rules (a `[TypeAlias<T>]`'s `IsValid`, its `[Invariant]` members, a closed enum's members, and the rules of the types of its fields) are assumed where the value enters a method: a parameter, `this` in an instance method, a call's result, an element or field read from one of those. So they are checked wherever a value goes into one of these: a call's arguments, a call's receiver, a return value. `(a with { Balance = -100 }).ReadBalance()` must meet `Account`'s invariant, because `ReadBalance` assumes it of `this`. `new PosInt(x)` of a type alias is checked at the `new`, because the generated constructor throws for an invalid `x`. Code that is not `[Verifiable]` is not checked: a record with an `[Invariant]` that it builds with `new` and passes in is trusted, so build such values through an `[InboundPort]` gate (a type alias cannot be built invalid outside `default`). The same rules are assumed of, and checked for, every value inside a value: a nullable's payload, the elements of a sequence, the values of a dictionary, a `Result`'s payload, and the fields of a record, struct or tuple, generic or not (`Box<PosInt>`, `(PosInt, int)`, a plain public field). The result of a generic method is not assumed to keep the rules of its type argument, since the method was checked against `T`, which has none, and `default(T)` or `new T()` may have made it: `MakeDefault<PosInt>().Value > 0` is not proved, and a `T` that is a closed enum is not assumed to be a declared member. Its postconditions still hold. This applies only where a value of `T` can be stored: a generic type none of whose stored fields depends on a type parameter (the unit of a `Quantity<TUnit>(decimal Value)`) keeps all its rules, as the generic code was checked against them (#203). Reading `Length` of a `[TypeAlias<string>]` value needs its `Value` proved non-null, like a string's `Length` (the generated `Length` reads `Value.Length`), which matters when `IsValid` lets null in. Before #145 the receiver of a call was not checked, so `new PosInt(-1).ReadPos()` proved `ReadPos() > 0`, and values inside generic records, tuples, plain fields and dictionaries were assumed valid but not checked. An element read from a sequence or a dictionary (`xs[i]`, `d[k]`, `foreach`) keeps its type's rules only when the collection came in from outside (a parameter, `this`, a call's result, a field or element of one of those): one built in the method holds whatever was put in it, which the prover sees, so `ImmutableList<Account>.Empty.Add(new Account(x))[0].Balance >= 0` is not proved, while the same read from a list built of accounts that came in is. A value a loop carries round (a local or parameter assigned in the body) is assumed at the head of the loop to keep its type's rules, so it is checked on entry and after every pass, like an invariant: `a = new Account(x)` in a loop body needs `x >= 0`. Before #152 both were assumed without a check.

**`using` calls `Dispose` on every way out.** A `using` statement or declaration calls the resource's `Dispose` wherever its scope is left: at its end, at a `return` (after the returned value is computed, before the postconditions are checked), and at a `break` or `continue`. That call is checked like any other: `Dispose`'s preconditions must hold there, and its postconditions are assumed after it. The resource must be a struct or a sealed class whose `Dispose` is `[Verifiable]` (or `[PureAxiom]`); anything else is `VER101`, since a `Dispose` the prover cannot see would run unchecked. A `foreach` over a modelled sequence (see [Proving loops](#proving-loops-specloopinvariant--specdecreases)) disposes its framework enumerator, which changes nothing the prover tracks. Only normal exits are followed: verified code cannot throw (`throw` is `VER005`, and every operation that could throw is a proof obligation), so the `Dispose` an exception would run is reached only after a check that already failed. Before #151, the `Dispose` a `using` runs was not checked at all.

**Iterators take preconditions only.** An iterator (a method with `yield return` or `yield break`) may have `Spec.Requires`, and its body is checked (division, overflow, callee preconditions). A `Spec.Ensures` or `Spec.EnsuresWhen` on it is `VER101`: it is about the sequence the iterator yields, which the prover does not build. Return an `ImmutableArray<T>` built in the method instead. Before #151, such a postcondition, even `Spec.Ensures(false)`, was accepted with nothing checked.

**Writes through a reference.** `ref` and `ref readonly` locals are `VER001`: a write to what one refers to would change what it reads. A write through a `ref` conditional (`(flag ? ref x : ref y) = 42`, also `++`, `+=` and nested conditionals) changes exactly the variable the condition picks; one that may refer to something other than a local or parameter is `VER101`. A variable passed as an `out` or `ref` argument (to `Math.DivRem(a, b, out rem)`, or to a `[PureAxiom]` method) holds an unknown value of its type after the call, since no contract says what the callee stored there. Before #151, the variable kept its old value.

**A write inside `?:`, `&&`, `||` or `??` happens only on its path.** Where the prover follows a constructor's body at `new` (`A = flag ? (x = 10) : 0; B = x;`), an assignment or `++` inside one arm of `?:`, or on the right of `&&`, `||` or `??`, changes the variable only when that operand runs. Before #151 it was applied on every path, so `B == 10` was proved when `flag` was false.

**Named arguments bind by name.** Arguments are evaluated in the order they are written and then bound to their parameters by name, for every call: methods, constructors (including a constructor body the prover follows) and the framework calls it models, such as `new DateOnly(year: 2024, day: 1, month: 2)` (1 February) or `ImmutableArray.Create(item2: "B", item1: "A")` (`["A", "B"]`). Where a modelled framework call reads its arguments by parameter, named arguments written out of order of which one assigns a variable (`new TimeSpan(seconds: s++, hours: 0, minutes: s)`) are `VER101`: assign the value to a local first. Before #151, some of these calls read the arguments by position, and a followed constructor evaluated them twice.

### Proving loops (`Spec.LoopInvariant` & `Spec.Decreases`)

**Problem:** Loops can loop forever or drift out of bounds unless you state what stays true each step and why the loop must stop.

**Solution:** Inside any loop (`while`, `do`, `for` or `foreach`) in a `[Verifiable]` method, add `Spec.LoopInvariant(cond, because)` and `Spec.Decreases(measure, because)`:

```csharp
var i = 0;
while (i < lines.Count)
{
    Spec.LoopInvariant(
        i >= 0 && i <= lines.Count && debits >= 0m && credits >= 0m,
        "Index stays in range and running debit/credit sums never go negative.");
    Spec.Decreases(
        lines.Count - i,
        "Remaining journal lines shrink by one on each iteration.");

    // process lines[i]
    i = i + 1;
}
```

Z3 checks four facts automatically:
1. `LoopInvariant` holds right before entering the loop.
2. `LoopInvariant` still holds at the end of every iteration.
3. `Decreases` starts `>= 0`.
4. `Decreases` stays `>= 0` and strictly drops on every iteration that goes round again. The measure is read at the top of the body, so a pass after which the loop condition fails (the loop exits) may leave it negative; for `for (; i < j; i++, j--)` with `Spec.Decreases(j - i, ...)` that last pass is fine.

**The rules.**
- `Spec.LoopInvariant` and `Spec.Decreases` are the first statements of the loop body, before any other statement. They are checked where the loop is entered and at the top of every pass, so one written further down would not mean what it says; it is a `VER101` error.
- Every `while`, `do` and `for` loop needs a `Spec.Decreases`. Without it nothing shows the loop ends, and a proof about what follows it would hold without ever being used; it is a `VER101` error. A `foreach` over a finite collection ends on its own and needs no measure, but it still needs a `Spec.LoopInvariant`: a `while`, `do` or `foreach` body with neither call is `VER005`.
- Loops can be nested. Each loop has its own invariant and measure; an inner loop runs all its passes on every pass of the outer one.
- `foreach` over an `ImmutableArray<T>` or `ImmutableList<T>` hands out the items of the sequence, so facts about them from `Spec.Requires` (for example `xs.All(...)`) hold for each item. The loop does not know which item it is on. A collection that may be null (`ImmutableList<int>?`) must be checked first, since `foreach` over null throws.

### Recursion

A method that calls itself, or that is part of a cycle of `[Verifiable]` methods that call each other, needs a termination measure at the top of each of them: `Spec.Decreases(measure, because)`, a non-negative `int` or `long` expression over the parameters. At every recursive call the measure of the callee must be `>= 0` and smaller than the caller's measure on entry. A recursive method without one is a `VER101` error; a measure that does not go down is a `VER102` proof failure. Without this, a method that never returns would prove any postcondition.

```csharp
public static int Sum(int n)
{
    Spec.Requires(n >= 0 && n <= 200, "Small non-negative input.");
    Spec.Ensures<int>(r => 2 * r == n * (n + 1), "Triangle number.");
    Spec.Decreases(n, "n goes down by one at each call.");
    return n == 0 ? 0 : n + Sum(n - 1);
}
```

### Totals (`Spec.Sum`)

`Spec.Sum(start, end, k => term)` is the sum of `term` for every `int` index `k` with `start <= k < end`. There are five overloads, by the type of the term: `int`, `long`, `decimal`, `double` and `float`. A range with `end <= start` is empty and sums to `0`. Use it anywhere `Spec.ForAll` works: in `Spec.Requires`, `Spec.Ensures`, `Spec.LoopInvariant`, `[Invariant]` members, and in ordinary code. The term is a single-expression lambda that only reads, like the predicate of `Spec.ForAll`: a lambda of `Spec.ForAll`, `Spec.Exists`, `Spec.Sum` or a LINQ query that assigns or increments a variable (`k => last = k`) is a `VER101` error, because the prover reads the lambda as one formula and would lose the write.

```csharp
public static long Balance(ImmutableArray<long> entries)
{
    Spec.Requires(!entries.IsDefault && entries.Length <= 1000 &&
        entries.All(e => e >= -1_000_000 && e <= 1_000_000), "Bounded ledger.");
    Spec.Ensures<long>(r => r == Spec.Sum(0, entries.Length, k => entries[k]), "The balance is the sum of the entries.");
    long total = 0;
    for (var i = 0; i < entries.Length; i++)
    {
        Spec.LoopInvariant(i >= 0 && i <= entries.Length &&
            total >= -1_000_000L * i && total <= 1_000_000L * i &&
            total == Spec.Sum(0, i, k => entries[k]), "total is the sum of the entries before i.");
        Spec.Decreases(entries.Length - i, "i goes up.");
        total += entries[i];
    }
    return total;
}
```

`LedgerEngine.SumEntrySides` and `LedgerEngine.ComputeTrialBalance` in the AccountingApp sample state their totals this way.

**How it is proved.** Each distinct term gets its own function in Z3, defined by `sum(s, e) = 0` when `e <= s`, and otherwise `sum(s, e - 1) + term(e - 1)`. The definition is not a quantified axiom. At each place a sum is used, the analyzer states two steps of it (for `e` and for `e - 1`), or every step when both bounds are constants at most 64 apart. Z3 never unfolds a sum on its own, so there are no trigger loops and proofs stay fast. (Z3's recursive functions, `define-fun-rec`, were tried first. With a bounded length they unfolded sums hundreds of levels deep before finding one-step proofs, and the queries ran out of time.) One step is what a loop needs: from `total == Spec.Sum(0, i, ...)` it follows that `total + term(i) == Spec.Sum(0, i + 1, ...)`. An empty range is `0`, a range of one term is that term, and a short constant range is computed completely. A wrong total gives a `VER102` counterexample.

**Laws of exact sums (#203).** When the sum adds exactly (`int` and `long` sums, and `decimal` sums whose terms can never make a partial sum round, such as `(decimal)xs[k]` of `int` items), the analyzer also states two facts that hold by induction:

- the step at the start of the range, `sum(s, e) = term(s) + sum(s + 1, e)` when `s < e`, which a loop that counts down needs (`total == Spec.Sum(j, n, ...)` with `j--; total += term(j)`);
- the split law, `a <= b <= c` implies `sum(a, c) == sum(a, b) + sum(b, c)`, for each two sums of the same term used in the method that share an end point (one ends where the other starts, or both start or both end at the same place).

They are not stated for a `decimal` sum that may round: `decimal` `+` rounds each step, so it is not associative. On every runtime, `Spec.Sum(0, 3, ...)` of `[1e28, 0.5, 0.5]` is `1e28` (each `0.5` is rounded away), but `Spec.Sum(0, 1, ...) + Spec.Sum(1, 3, ...)` is `1e28 + 1`. Nor are they stated for `double` and `float` sums: `fp.add` rounds each step too. The `+` in `Spec.Sum(0, k, ...) + Spec.Sum(k, n, ...)` is ordinary C# arithmetic, checked for overflow like any other: to show it fits, bound the two sums, for example with a lemma ([Lemmas](#lemmas-ghost)).

**Updated sequences.** When a method sums a sequence and also its update (`entries.Add(x)` in a ledger's `Post`), a frame lemma links the two sums: over any range they are equal unless the two sequences differ at some index in it. Then the sum over the new entries below the old length is the old sum, and one step adds the new entry:

```csharp
public static Ledger Post(Ledger ledger, long amount)
{
    Spec.Requires(ledger is not null && !ledger.Entries.IsDefault && ledger.Entries.Length < 1000, "A ledger with room.");
    Spec.Requires((decimal)ledger.Balance == Spec.Sum(0, ledger.Entries.Length, k => (decimal)ledger.Entries[k]), "Balanced.");
    Spec.Requires(amount >= -1_000_000 && amount <= 1_000_000 && ledger.Balance >= -1_000_000_000 && ledger.Balance <= 1_000_000_000, "Bounded.");
    Spec.Ensures<Ledger>(r => r is not null && !r.Entries.IsDefault &&
        (decimal)r.Balance == Spec.Sum(0, r.Entries.Length, k => (decimal)r.Entries[k]), "Still balanced.");
    return new Ledger(ledger.Entries.Add(amount), ledger.Balance + amount);
}
```

The lemma is used for terms that read the sequence only at the index (`xs[k]`, `xs[k].Amount`).

**What does not prove.** Other facts that need induction over a range of unknown length are out of reach on their own: `Spec.Sum(0, n, k => 1) == n`, `Spec.Sum(0, n, k => xs[k]) <= 100 * n`, and the split or first step of a `decimal` sum that may round. They fail with `VER102`, and the counterexample may hold only for the steps the analyzer stated, not for the real sum: read it as "not proved". Prove such a fact with a `[Ghost]` lemma ([Lemmas](#lemmas-ghost)), or with a loop whose invariant keeps the bounds you need, as in the example. Terms with multiplication of unknowns (`k => (long)k * k`) are nonlinear and often undecided (`VER103`).

**Overflow.** At run time `Spec.Sum` returns the exact sum and throws `OverflowException` when that sum does not fit the result type. The partial sums never overflow on the way (`int` terms add up in a `long`, `long` terms in an `Int128`), so the order of the terms does not matter. The prover reads the sum as an exact integer (for `decimal`, see below) and checks, wherever `Spec.Sum` is evaluated, that it is within the range of the result type. That check is made in every arithmetic mode, also under `[UncheckedArithmetic]`, because `Spec.Sum` itself always checks, as `decimal` arithmetic does. If it fails, it is a `VER102` `Overflow`. Its result is never assumed to be in range, since that would make its own check pass by assumption. The term's own arithmetic is checked like the body of `Spec.ForAll`, for every `k` in the range.

- **Widen the terms.** A range has fewer than 2^32 indices, so `int` terms of a `long` sum, and `int` or `long` terms of a `decimal` sum, can never overflow: there is nothing to check. Write `k => (long)xs[k]` or `k => (decimal)entries[k]`. For terms narrower than the result (`byte` terms of an `int` sum), the prover knows that `n` terms add up to at most `n` times the largest value, so a bound on the length is enough.
- **Items with their own rules.** When the term reads elements of a sequence (`amounts[k].Value`, `order.Lines[k].Amount`), each element is a value of its type, so its TypeAlias `IsValid` and `[Invariant]`s hold, as they do wherever an element is read. They are assumed at the indices the analyzer unfolds. For the overflow check, the prover also knows that if every term is within the result type's range divided by 2^32 - 1 (about ±1.8 · 10^19 for `decimal`, ±2^31 for `long`), the sum fits. So a `decimal` total of amounts that are at most 1000 by their alias, or of order lines whose amount is quantity times unit price by an invariant, with both bounded, proves with no bound on the length. No quantifier is added: the check picks one index, a fresh constant standing for an index whose term would be out of bounds, and the element rules at that index. Item rules do not make an `int` sum of `int` items safe: 2^31 - 1 items of 1000 do not fit.
- **Same-type sums** (`int` terms of an `int` sum) need the bound from somewhere else: usually a loop invariant that bounds the running total, as in the example.
- **`decimal`.** The terms are added one by one with `decimal` `+`, in index order, exactly as a loop `total += term(k)` would, so the result and its rounding are the loop's, and the prover reads it the same way: each step is the rounding of the exact step, the same rounding as the loop's `+` (#163). A partial sum that leaves the `decimal` range does not throw: it is kept exactly until the sum is back in range, where it is rounded as `+` rounds; `Spec.Sum` throws only when the final sum is outside `decimal.MinValue..MaxValue`. Terms with a known size and scale (such as `(decimal)entries[k]` of `long` entries) add up exactly.
- **`double` and `float`.** The terms are added one by one from `+0.0` (`+0.0f`), in index order, each with the type's own `+` (nearest-even, one rounding per term), exactly as a loop `var total = 0.0; ... total += term(k);` would, so the result and its rounding are the loop's, and the prover reads it the same way (`fp.add` per step). An empty range is `+0.0`; the sum of one `-0.0` is `+0.0`; NaN and infinities propagate as in a loop. Floating-point addition is not associative, so `Spec.Sum(0, 3, k => xs[k])` is `(0 + xs[0] + xs[1]) + xs[2]`, never `xs[0] + (xs[1] + xs[2])`. It never throws and has no overflow check (an overflow is an infinity, as in the loop). A term that calls a math library function (`Math.Sin(xs[k])`) is `VER101`: compute it in a local first. A loop whose invariant states `total == Spec.Sum(0, i, ...)` over `double` or `float` terms proves, but the check that the assumptions are satisfiable can run out of its budget and report `VER106` (a warning: nothing is claimed wrongly, the proof is just not confirmed non-vacuous); simplify the loop or split it into helpers if that happens. **C# 12 and earlier:** a `ulong` term converts to both `decimal` and `double`, which is ambiguous before C# 13 (the `double` and `float` overloads have `[OverloadResolutionPriority(-1)]`, which C# 13 honours): write `k => (decimal)xs[k]` or `(double)xs[k]`.

**Limits.**
- The term is a single-expression lambda.
- `Spec.Sum` may be nested in `Spec.ForAll`, `Spec.Exists` and another `Spec.Sum` (for prefix sums: `Spec.ForAll(0, n, j => prefix[j] == Spec.Sum(0, j, k => xs[k]))`), but not inside the lambda of a LINQ query such as `xs.All(...)` (`VER101`). A sum nested in another sum's term gets no unfolding steps, so facts about it rarely prove.
- Under `[CheckedArithmetic]` (bit-vectors) the sum's value is a bit-vector and its overflow check uses a separate exact sum, twice as wide. Loops prove with widened terms (`k => (long)(k % 2)` in a `long` sum), which need no check; the check of a same-type sum (`int` terms of an `int` sum) does not prove there, because nothing links the running total to the exact sum. Use the integer model (the default) for those.

### Lemmas (`[Ghost]`)

A lemma is a fact proved once and used where it is needed: a `static void` method of a `[Verifiable]` type, marked `[Ghost, Conditional("VERIFIABLE_SPEC")]`, whose fact is its `Spec.Ensures` (#203). It is proved where it is declared, like any method. A recursive call to itself is the induction step, so a recursive lemma needs a `Spec.Decreases` (see [Recursion](#recursion)): without it the call would assume what it proves. Verified code calls it as a statement; the call must meet its preconditions (`VER102` otherwise), and after it the lemma's postconditions are assumed, on that path only. `[Conditional("VERIFIABLE_SPEC")]` makes the compiler remove each call, so a lemma costs nothing at run time.

```csharp
[Ghost, Conditional("VERIFIABLE_SPEC")]
public static void Bounded(ImmutableArray<int> xs, int s, int e)
{
    Spec.Requires(!xs.IsDefault && 0 <= s && s <= e && e <= xs.Length && xs.All(x => x >= 0 && x <= 100), "Small items.");
    Spec.Decreases(e - s, "The range gets shorter.");
    Spec.Ensures(Spec.Sum(s, e, i => (long)xs[i]) >= 0 && Spec.Sum(s, e, i => (long)xs[i]) <= 100L * (e - s), "At most 100 a term.");
    if (s < e) Bounded(xs, s, e - 1);   // the induction step
}

public static long Halves(ImmutableArray<int> xs, int k)
{
    Spec.Requires(!xs.IsDefault && 0 <= k && k <= xs.Length && xs.All(x => x >= 0 && x <= 100), "k inside.");
    Spec.Ensures<long>(r => r == Spec.Sum(0, xs.Length, i => (long)xs[i]), "The total.");
    Bounded(xs, 0, k);                  // so the + below cannot overflow
    Bounded(xs, k, xs.Length);
    return Spec.Sum(0, k, i => (long)xs[i]) + Spec.Sum(k, xs.Length, i => (long)xs[i]);   // the split law
}
```

- Any other call of a `[Ghost]` member from code is `VER006`: a `[Ghost]` function (one that returns a value) only inside a contract, and a lemma without `[Conditional("VERIFIABLE_SPEC")]` not at all, since it would run proof-only code. A lemma may call other lemmas, and is checked for termination like any recursive method; a lemma whose preconditions can never hold is `VER105`.
- A lemma outside a `[Verifiable]` type is not proved, so it is not a lemma: calling it is `VER006`. A lemma of another assembly built with `Verifiable.Generators` exports its preconditions and postconditions, and is used the same way.

---

### Writing contracts with helpers

A pure helper in the same compilation can describe its result with its body. For example, this projection needs no field-by-field postcondition on `Project`:

```csharp
public record OrderDto(int Id, int Extras);
public readonly record struct OrderState(int Id, int Extras);

[Verifiable]
public static class Orders
{
    static OrderState Project(OrderDto dto, bool includeExtras = true) =>
        new(dto.Id, includeExtras ? dto.Extras : 0);

    public static OrderState Adapt(OrderDto dto)
    {
        Spec.Ensures<OrderState>(s => s.Extras == dto.Extras);
        return Project(dto);
    }
}
```

`Adapt` calls `Project` with `includeExtras: true`; the default is **not** a precondition on `Project`. Explicit callers can still pass `false`. The verifier can expand a supported, statically resolved helper with an expression body or a single return after leading `Spec.Requires` or `Spec.Ensures` statements. A generic helper, or a member of a generic type, is expanded for the type arguments of the call (#203): each instantiation gets its own SMT sorts (`Interval<int>` and `Interval<string>` are different datatypes), while what the code does with a value of a type parameter stays what was proved for every type argument. So equality on a value of a type parameter (`==` or `Equals` on a record with a `T` field, `Contains` on an `ImmutableArray<T>`) and `is null` on one are refused with VER101 (a `T` may be a class whose `Equals` is anything, even false for itself), and generic math (`T.Zero`, `a + b` with `INumber<T>`) is refused (VER006); calls through an unsealed virtual member stay refused. Each argument of an expanded helper is named once (a `define-fun`), so nested helpers (`H2(a, b) => H1(H1(b, a), H1(a, b))`) grow linearly instead of exponentially (#218). Recursive definitions are not expanded. Use `[Ghost]` for a helper intended only for specifications (a `[Ghost]` `static void` method is a lemma, see [Lemmas](#lemmas-ghost)). A call inside a specification must still satisfy the helper's preconditions.

Nullable expressions work in both the implementation and the contract. For `decimal? value`, `value >= 10m` is false when `value` is null, and `value ?? 0m` returns zero in that case. For a struct instance method, use a boolean postcondition such as `Spec.Ensures(Spec.Result<bool>() == (Left != 0 || Right != 0));` to avoid capturing `this` in a lambda.

### Supported domain primitives & pure pipelines

- **Strings & Regular Expressions:** `string.IsNullOrEmpty`, `string.IsNullOrWhiteSpace` (Unicode whitespace), `Trim()`, `Contains`, `StartsWith`, `EndsWith` (ordinal only: `StartsWith(string)` and `EndsWith(string)` without a `StringComparison` are culture-sensitive, so they are rejected with VER101, as are non-ordinal `StringComparison` values; write `StringComparison.Ordinal`; `Contains(string)` and the `char` overloads are ordinal already). Reading `s.Length` or calling a string method needs `s` proved non-null, and `x.Value` or `(int)x` on a nullable needs `x.HasValue`. Positional patterns are modelled on tuples (`(a, b) switch { (> 0, _) => ... }`, `(a, b) is (> 0, _)`) and on records through their own compiler-written `Deconstruct` (`p is (0, > 0)`, #203), which gives the members named like the primary-constructor parameters, in that order, as a deconstruction does; a null record class matches no positional pattern, and a hand-written, extension or framework `Deconstruct` is rejected with VER101. List patterns (`[]`, `[var x]`, `[var first, .. var mid, var last]`) are modelled on `ImmutableArray<T>`, `ImmutableList<T>`, `ReadOnlySpan<T>` and `string` (#203): the pattern reads the length, then each item (those after a slice counted from the end), and the slice is `Slice(start, length)` (`Substring` for a string), read as those members are. Reading the length of a default `ImmutableArray` throws `NullReferenceException`, so a list pattern on one must be proved not default, except `[..]` alone, which reads nothing and matches every array. A null `ImmutableList` or string matches no list pattern, not even `[..]`. A list is tested where the compiler's nullable analysis says it may be null, and trusted where it says it is not; a string is always tested, as its annotations are trusted nowhere, so a switch of list patterns on a string that may be null needs a `null` arm. A default span is empty. A missing case of either kind in a switch expression is reported (`SwitchExpressionException`). A pattern that tests a type other than the subject's own (`b is Derived { A: 1 }`) and other pattern kinds that are not modelled, such as list patterns on a `Span<T>` or another list type, are rejected with VER101. A deconstruction (`var (a, b) = value;`) is modelled for a tuple and for a record's own `Deconstruct` (of another assembly, see the `Deconstruct` marker above), which gives the members named like its primary-constructor parameters, in that order, and throws for a null record (#131); any other `Deconstruct` (hand-written, an extension method, a framework one such as `DateOnly.Deconstruct`) is refused with VER101. Before #131 a record's parts were read by field position (wrong for a derived record, whose base fields come first), `DateOnly.Deconstruct` assigned nothing, and a hand-written one gave unknown values without checking it does not throw. Bounded `string.Join` (up to 32 literal/`params` elements) and `char.ToString()` lower directly to Z3 string theory with path-guarded non-null receiver/argument checks. Static `Regex.IsMatch(input, constPattern[, options])` (the `input` may also be a `ReadOnlySpan<char>`: a parameter, `s.AsSpan()`, `(ReadOnlySpan<char>)s` or `ReadOnlySpan<char> span = s;`, see Spans below), `[GeneratedRegex]` factories, and `static readonly Regex` fields with constant patterns translate a decidable subset (anchors `^`/`$`/`\A`/`\Z`/`\z`, character classes, quantifiers, grouping, alternation) to Z3 `str.in_re` and always require non-null input. A pattern made only of anchored literal alternatives (`^ab`, `cd$`, `\Aab\z`, `^a|b$`, with metacharacters escaped by a backslash) is modelled directly as a prefix, suffix, equality or substring test (`$` and `\Z` also match before a final `\n`), which lets the solver prove claims that compare it with `StartsWith`/`EndsWith`; any other pattern, and the options `IgnoreCase`, `Multiline`, `RightToLeft` and `ECMAScript`, use the general `str.in_re` model. A quantifier on an anchor (`^*`, `^{2}`, `$?`) is rejected with VER101, as are patterns .NET itself refuses (a quantifier with nothing to repeat such as `{2}a`, or stacked quantifiers such as `a{2}{3}` and `a*{2}`); a `{` that does not form a valid `{n}`, `{n,}` or `{n,m}` stays literal text. Character class subtraction (`[a-z-[aeiou]]`, also after a single character as in `[A-[A]]`) is modelled as .NET evaluates it (the subtraction applies after any negation and must be the last element of the class); it is not modelled under `RegexOptions.ECMAScript`. A `[GeneratedRegex]` with a finite `matchTimeoutMilliseconds` is rejected with VER101, because `IsMatch` can then throw `RegexMatchTimeoutException`; leave the timeout out (or pass `Timeout.Infinite`).
- **Enums & Closed-Domain Verification:** Every `enum` input automatically carries its underlying integral bounds (e.g. `0..255` for `byte`-backed enums), and checked/unchecked casts (including nullable targets and exact enum-to-`decimal` conversions) are modeled accurately. By default enums remain open to match C# runtime casting semantics; opt into closed-domain axioms (constraining non-`[Flags]` enums to declared members so newly added enum values surface missing branches as `VER102`) either project-wide via `<VerifiableClosedEnums>true</VerifiableClosedEnums>` or per enum with `[Verifiable] public enum OrderStatus { ... }`.
- **Object-Initializer Projections, Write-Once Boundary DTOs & `[MapTo]`:** Pure single-expression helpers expand both positional record constructors (`new State(dto.A, dto.B)`) and object initializers (`new State { A = dto.A, B = dto.B }`). Constructing and immediately initializing an external mutable boundary DTO in a single `new TargetDto { ... }` expression is supported for field-level postconditions, while post-init mutation (`VER001`) and reference-identity `==`/`Equals` on non-record classes (`VER101`) remain rejected. To eliminate 1:1 projection boilerplate, apply `[MapTo(typeof(OrderState))]` (with optional `MethodName = "..."`) on a source DTO type to generate a `[Verifiable]` extension method (`dto.ToOrderState()`), or apply `[MapTo]` on a `static partial` mapper method (`public static partial OrderResponse ToResponse(OrderDto dto);`) when mapping external types. Missing fields or non-implicit type mismatches emit `VER203` (use `[InboundPort]` when validating raw primitives into `[TypeAlias<T>]`).
- **Defaults and collections:** a reference left at its default is null, not an empty collection or a default object (#152). `default(S)`, `new S()` or a construction that leaves a field of `S` unset gives that field its default: a reference-type field that is not declared nullable (`ImmutableList<int> Items`) would then be null, and reading it throws, so such a value is refused with VER101 unless an initializer or constructor sets the field; a nullable field (`ImmutableList<int>? Items`) is null, and must be checked before it is read. An `ImmutableArray<T>` field is default (`IsDefault`), as before. Before #152, `default(Holder).Items.Count` was proved to be 0.
- **Text, chars and invariant parsing (#201):** these are exact unless noted, in code and in specifications:
  - `string.Empty` is `""`. `s[i]` is the UTF-16 code unit at `i` (it needs `s` non-null and `0 <= i < s.Length`).
  - Ordinal search and comparison: `Substring(start[, length])`; `IndexOf` of a `char` (optionally with a start and a count) or of a string with `StringComparison.Ordinal`; `LastIndexOf(char)` and `LastIndexOf(string, StringComparison.Ordinal)` (`LastIndexOf("")` is the length); `Equals(t, StringComparison.Ordinal)`, the static `string.Equals(a, b[, StringComparison.Ordinal])`; `string.CompareOrdinal(a, b)` and `string.Compare(a, b, StringComparison.Ordinal)`, of which only the sign is known (the runtime returns a difference such as 31, not -1/0/1); a null string sorts first.
  - Transforms: `Replace(char, char)`, `Replace(string, string?[, StringComparison.Ordinal])` (an empty or null old value throws), `Trim(char)`, `TrimStart()`, `TrimEnd()` and their one-char forms (white space is `char.IsWhiteSpace`'s set, the same on .NET 8 to 11), `PadLeft`/`PadRight` (a negative width throws), `string.Concat` of 2 to 4 strings or of strings written out (null reads as empty), and `ToUpperInvariant`/`ToLowerInvariant`: these keep the length and map ASCII by the ASCII rule; a non-ASCII code unit maps to an unknown one (the Kelvin sign U+212A lowers to an ASCII `k`).
  - Each throw is an obligation you must prove: a null receiver or argument, an index, start or count out of range, a negative width, an empty old value. The culture-sensitive overloads (`IndexOf(string)`, `Compare(a, b)`, `ToUpper()`, a non-ordinal `StringComparison`) stay refused. `LastIndexOf`, `Replace(char, char)`, the trims, the pads and the invariant casing of a string are not supported inside a quantified predicate (`Spec.ForAll`, a LINQ lambda; VER101): compute them before it.
  - `char`: `IsAscii`, `IsAsciiDigit`, `IsAsciiLetter`, `IsAsciiLetterLower`, `IsAsciiLetterUpper`, `IsAsciiLetterOrDigit`, `IsAsciiHexDigit`, `IsAsciiHexDigitLower`, `IsAsciiHexDigitUpper` (these include `0`-`9`), `IsBetween` (with `max < min` it wraps: `c >= min || c <= max`) and `IsWhiteSpace` are exact. `IsDigit`, `IsLetter`, `ToUpperInvariant` and `ToLowerInvariant` are exact on ASCII and unknown beyond it, since their Unicode tables change between runtimes.
  - `TryParse` with the invariant culture: `int.TryParse(s, CultureInfo.InvariantCulture, out var v)` and the same with `NumberStyles.Integer`, for `byte`, `sbyte`, `short`, `ushort`, `int`, `uint`, `long` and `ulong`, and `bool.TryParse(s, out var v)`. The out argument must be a local or `_`, and the call is not allowed in a specification. The integer grammar is exact: optional ASCII white space (tab to carriage return, and space; not U+00A0), an optional `+` or `-`, ASCII digits (leading zeros allowed), optional ASCII white space, then any number of `\0` chars; the value must fit the type (`"-0"` parses as 0 for the unsigned types). `bool.TryParse` accepts `true` or `false` in any ASCII case, with `char.IsWhiteSpace` chars and `\0` around it. A failed parse returns false and sets the out local to 0 (false). On a constant text the result is computed exactly; on other text the facts are exact but the solver may not decide claims that need the digits' value. `decimal`, `double`, `float`, `DateOnly`, `TimeOnly` and `Guid` parsing, and any other provider or style, stay refused: their grammars (exponents, `NaN`, rounding, date formats) are not modelled.
- **Which framework members verified code may use (#131):** one list decides, the manifest (`src/Verifiable.Analyzers/Bcl/BclManifest.Data.cs`): each framework member the prover models, with where it may be used (code, specifications or both) and the arguments it needs. The same list is printed as a table in [Framework members that `[Verifiable]` code may use](framework-members.md): for each member, where it may be used, what it can throw and what you must then prove, and what its arguments must look like. A test generates the table from the manifest, so it is always up to date. A framework member (declared in a `System.*` or `Microsoft.*` namespace of a referenced assembly) that is not listed is refused with VER006, whatever its type or namespace: before, every operator and conversion of a `System.*` type, every member of `ValueTuple`, `KeyValuePair`, `IComparable<T>` and `IEquatable<T>`, every property of `DateTime`, `DateOnly`, `DateTimeOffset`, `TimeSpan`, `Nullable<T>`, `IReadOnlyList<T>` and `IGrouping`, and every overload of `Math.Round`, `string.Join` or `Enumerable.GroupBy` was trusted by name, and the prover was the only check. A framework field is read only when it is a constant (an enum member, `int.MaxValue`), a tuple's element (`t.Item1`, `t.Name`) or listed (`string.Empty`, `Guid.Empty`, `DateTime.MinValue`, `ImmutableArray<T>.Empty`). The generator's constructor projections use the same list, so a constructor that calls `int.Parse` or `string.Format` is no longer exported as a projection.
  - **Newly refused (VER006)**, as they were never modelled (the prover refused most with VER101 already, when it was asked): `DateTime`/`DateOnly`/`DateTimeOffset` `Year`, `Month`, `Day`, `Hour`, `Minute`, `Second`, `Millisecond`, `DayOfYear`, `Kind`, `TimeOfDay`, `Date`, `UtcDateTime`, `LocalDateTime`, ...; `Equals(object)` of `Guid` and `ValueTuple`, and of the calendar types when the argument is typed `object` (a boxed value of a known type, or `null`, is fine), the calendar types' static `Equals(a, b)`; `ValueTuple.Create`, a tuple's `ToString`, `GetHashCode` and `CompareTo`; `KeyValuePair.Create`, `Deconstruct` and `ToString`; `IComparable<T>.CompareTo`; `IReadOnlyList<T>[i]`; the `IImmutableList`, `IImmutableDictionary` and `IImmutableSet` interface methods (use the concrete type); `GetEnumerator` and `MoveNext` called by hand (`foreach` is fine); `==` on `ImmutableArray`; `ImmutableDictionary.IsEmpty` and `ImmutableHashSet.IsEmpty`; `Select` and `Where` with an index; `GroupBy` other than `xs.GroupBy(k).Any(...)`/`.All(...)`; `string.StartsWith(string)` and `EndsWith(string)` (culture-sensitive: pass `StringComparison.Ordinal`); `Math.Round(double, digits)`, `Math.Round(double, MidpointRounding)` and the `MathF` forms; `Math.DivRem(a, b, out r)`; `TimeSpan.FromDays(int, int, ...)` and the other multi-part `From*`; `DateTime` to `DateTimeOffset`; the operators of any other framework type (`System.Index`, `BigInteger`, ...).
  - **Arguments:** where the model needs constants, the gatekeeper asks for them too (VER006): a constant `StringComparison.Ordinal`, a constant regex pattern and options, constant digits (0..28) and `MidpointRounding` for `decimal`/`Math.Round` of a `decimal`, an integral or finite constant count for `AddDays(double)`, `TimeSpan.FromHours(double)` and the like, the items written out for `string.Join` and `ImmutableList`/`ImmutableArray.Create`, and a `[GeneratedRegex]` or static readonly field as the receiver of `regex.IsMatch(s)`.
  - **Specifications:** a member the prover keeps as an unknown value (`bool.TrueString`, `KeyValuePair.Key` and `Value`, `IReadOnlyCollection<T>.Count`, `IGrouping.Key`, the `Count` of an immutable builder, sorted collection, queue or stack) may be used in code but not in a `Spec.*` contract (VER006): there its value would be unknown.
- **Framework constructors (#131):** `new T(...)` of a framework type is allowed only where the manifest lists it: a struct's `new S()` with no constructor of its own (every field zero, as `default(S)`) for the structs listed (the numeric types, `bool`, `char`, `Guid`, `TimeOnly`, the calendar types, `ValueTuple`, `KeyValuePair`, `ImmutableArray<T>`), `new T?(v)` and `new T?()`, `new ValueTuple<...>(a, b, ...)` with up to seven items, `new KeyValuePair<K, V>(k, v)` (it cannot throw; its `Key` and `Value` are unknown values), and the calendar constructors `DateOnly(y, m, d)`, `DateTime(ticks)`, `DateTime(y, m, d[, h, min, s[, ms]])`, `TimeOnly(ticks)`, `TimeOnly(h, min[, s[, ms[, us]]])`, `DateTimeOffset(ticks, offset)`, `DateTimeOffset(y, m, d, h, min, s, offset)`, `TimeSpan(ticks)`, `TimeSpan(h, m, s)` and `TimeSpan(d, h, m, s)` (any argument values, with their range obligations; see the calendar bullet below). Any other one (`new string('a', n)`, `new Guid(s)`, `new decimal(n)`, `new Version(...)`, `new object()`) is refused with VER006, and the prover refuses it too (VER101). Before #131 such a construction was the type's default value, so `new string('a', 3).Length == 0` and `new decimal(5) == 0` were proved and `new Guid(s)` was never checked to throw; `new int?(5)` was taken for `null`. The exception of a `throw` is not judged here: the `throw` itself is VER005.
- **Framework methods without a model (#131):** a call to a framework member the prover has no model for is refused (VER006 by the gatekeeper, VER101 by the prover) instead of being an unknown value with no check that it does not throw, so `char.IsDigit(s, i)` (throws for an index outside `s`) and `Math.Round(x, digits)` on a `double` are refused; so is calling a delegate. (`char.IsDigit(c)`, `char.IsLetter(c)` and `char.IsWhiteSpace(c)` on a `char` were unknown values until #201, which models them.) `decimal.Add`, `Subtract`, `Multiply`, `Divide` and `Remainder` are checked as `+ - * / %`.
- **Keys of dictionaries and sets:** an `ImmutableDictionary<K, V>` and an `ImmutableHashSet<T>` are modelled with the key type's default comparer. A key type whose equality the model of a map cannot follow is refused with VER101 on lookups and updates: a `DateTimeOffset` (two keys at the same instant are one key whatever their offsets; key by `UtcTicks`), a record or struct holding one, an immutable collection or a class (compared by reference), and a type with its own `Equals`. A call that takes a comparer (`ImmutableDictionary.Create(comparer)`, `WithComparers`, ...) is refused with VER101. The parameterless `ImmutableDictionary.Create<K, V>()` and `ImmutableHashSet.Create<T>()` are the empty collection. A dictionary or set passed in from code that is not `[Verifiable]` is trusted to use the default comparer (see docs/trusted-core.md).
- **`ImmutableList.Create` / `ImmutableArray.Create`:** modelled when the items are written out at the call (`Create(a, b)`, `Create(new[] { a, b })`, `Create([a, b])`). Any other overload or argument (an array that may be null, which throws, a span, `Create(array, start, length)`) is refused with VER101; before #152 such a call gave an unknown list and was never checked to throw.
- **Constructors:** `new T(...)` of a positional record stores each argument in the property named like its parameter; a derived positional record does too when its base call passes parameters straight through to the base parameters of the same name (`record Leaf(int A, int B) : Base(A)`, #131); with any other base call (`: Base(B)`, `: Base(5)`) it is VER101. A constructor with a body is followed, for a class, a struct or a record alike (#131: before, a class was always refused), only when its body is plain `Member = expression` assignments from its parameters, after its `Spec` contracts. It is refused with VER101 when it branches, calls `: this(...)` or `: base(...)`, assigns a property whose `set`/`init` accessor is hand-written (`set => field = Math.Max(0, value)`), or when the parameterless base constructor it calls implicitly runs code of its own. Before #131 those last two were taken as plain stores, which proved false claims.
- **`with` on records:** `x with { P = v }` copies every field of `x` except the ones named, on a `record struct` and on a sealed `record` class. The same rules hold for a `with` inside a contract (before #131 there only the other-assembly rule was checked, so a postcondition was proved for an unsealed record whose derived copy constructor changes a field). It is refused with VER101 when the result may not be a plain copy: a record class that is not sealed (a derived record's copy constructor may copy more or change fields), one with a hand-written copy constructor (its own or a base record's), or a possibly-null receiver (`T?`). It is also refused (#131), like an object initializer, when it sets a member that is not a stored field or whose `set`/`init` accessor is hand-written (`init => field = Math.Max(0, value)`, or one that stores to another field): the accessor may not store the value as written, and before #131 such a write was dropped or taken for a plain store. The result of `with` on a record class is a new object, and object identity is not modelled (`ReferenceEquals` is refused with VER006).
- **Virtual members:** a virtual, abstract or interface member is followed (its body inlined, or the exact override's contract used) only when the receiver's type is a sealed class or a struct, seen through any cast: then the override or interface implementation that type has is the one used. Otherwise a virtual method call is `VER101`, and a virtual property read is a fresh value nothing is known about (two reads are not assumed equal). A type parameter is never an exact type, even with `where T : struct, IFoo`: any struct may implement `IFoo` its own way. A `[Verifiable]` method that implements an interface method with `Spec.Requires`/`Spec.Ensures` (a default interface method with a contract) is `VER101`, as an override of a contracted method is. Before #150, `b.Read` on an unsealed record inlined the base getter, so `ReadBase(new Derived(0))` was proved to return the base value, and `t.Calc()` with `T : struct, ICalc` used the default method's contract.
- **`null` of a class or record class:** `null` is a case of its own in the model, never one of the objects, so building `new Flag(true)` says nothing about which flags a non-null `Flag?` can hold, and a record with no fields is still not null. `default` of a class type, and a class-typed field of a default struct, is `null`; a property pattern (`x is { ... }`) and a type pattern never match `null`. Before #150, `null` was a constant of the record's own sort, so for `record Flag(bool Value)` it had to be `Flag(false)` once `Flag(true)` was built, which proved that every non-null flag was set.
- **Dereferencing a class or record:** reading a property or field of `x`, calling a method on it, or `x with { ... }` throws when `x` is null, so `x` must be proved non-null under the path condition (`VER102` otherwise), as for strings. `x!` only silences the compiler: `Flag f = r!; f.Value` still needs `r` checked. Values that come in with a non-nullable type are taken to be non-null, as the nullable annotations say: parameters and `this`, their fields, call results, collection elements, and static fields and auto-properties. A local the loop assigns keeps a non-nullable class type only if it is non-null on entry and after each iteration, which is checked like a loop invariant (for a `var` local, when it holds a new object on entry). Before #150 a possibly-null receiver was refused (`VER101`) unless the path condition mentioned its name anywhere, so `if (r == null) return r.Value;` was accepted, and a field read or a local assigned from `r!` was never checked. A `null!` passed across a method boundary into a non-nullable parameter or field is not caught; the compiler's nullable warnings cover that.
- **Equality on records:** `==`, `!=` and `Equals` on a `record struct` or a sealed `record` class compare the fields. On a record class that is not sealed (an `abstract` one too) they are refused with VER101: the value may be a derived record, declared here or in another assembly, and the compiler's `Equals` also compares the runtime type (`EqualityContract`) and the derived record's fields, which the model does not hold. Seal the record, or compare the fields. This also applies when such a record is an element of a compared tuple or a field of a compared record. Comparing with `null` (`x == null`, `x != null`) never reaches `Equals` and stays modelled. Before #119, `a == b` on `record B(int X)` was proved from `a.X == b.X`, although a `record D(int X, int Y) : B(X)` instance is never equal to a `B`. `Equals(object)` with an argument of the record's own type is the typed comparison, and with `null` it is false.
- **`Equals(T)` on primitives (#194):** the instance `Equals` of `bool`, `byte`, `sbyte`, `char`, `short`, `ushort`, `int`, `uint`, `long`, `ulong`, `decimal`, `string` and `TimeOnly` is `==` (a `decimal` compares the value, so `1.0m` equals `1.00m`; a `string` compares ordinally, gives `false` for a null argument, and needs a non-null receiver like every other string member). `Equals(object)` stays on its own rules. `Nullable<T>.GetValueOrDefault()` is the value, or the type's zero for a null.
- **Equality on structs and classes (#131):** a plain struct's default `Equals` (`ValueType.Equals`) compares the fields, each with its own `Equals`, and is modelled so, also as `Equals(object)` with a value of the same struct; a struct with a `double`, `float` or `Half` field, or one holding a class, cannot be compared (VER101). A class compares by reference, which the model does not hold: `==`, `!=` and `Equals` on one are VER101 (the message names the class), except `x == null` and `x != null`, which test the reference and are modelled.
- **Hand-written `Equals` and `==` (#131):** such a method is user code, and the same rule holds on every route to it. Called directly (`x.Equals(y)`, `x == y` with your own operator, `x == y` on a record struct, whose `==` is its `Equals`), it is run when it is verified (its type is `[Verifiable]`) and refused with VER101 when it is not. Reached any other way it is VER101: as a field of a compared record or struct, as a tuple element, as a collection key, and through `==` on a record class, which compares the references before it calls `Equals`. Before #131, `x.Equals(y)` to an unverified `Equals` was left to the gatekeeper (VER006), and the messages differed by route.
- **Spans, memory, `^k` and ranges (#203):** a `ReadOnlySpan<T>` and a `ReadOnlyMemory<T>` are pure immutable sequences, a length and items: `Span<T>` is banned (VER002), so nothing aliases them or changes the items under them. A span or memory **of `char` is a string that is never null** (`default` and the span of a null string are empty), so a `ReadOnlySpan<char>` parameter works with `Regex.IsMatch` and the string members. Modelled: `Length`, `IsEmpty`, the indexer (`IndexOutOfRangeException` unless `0 <= i < Length`), `Slice(start)` and `Slice(start, length)` (`ArgumentOutOfRangeException` unless the range is inside), `ReadOnlyMemory<T>.Span`, `ImmutableArray<T>.AsSpan()` and `AsMemory()` (a default array gives an empty span: `AsSpan` does not throw as `Length` does), `string.AsSpan` and `AsMemory` with no argument, a start, or a start and a length (a null string is empty, so only a start and a length of 0 are allowed for it), a span made from a string (`ReadOnlySpan<char> s = text;`), a collection expression (`ReadOnlySpan<int> s = [1, 2, 3];`), spans as parameters and results of verified methods, and `foreach` over a `ReadOnlySpan<T>` of anything but `char`. A postcondition lambda cannot mention a span parameter (a ref struct cannot be captured): state it with `Spec.Ensures(Spec.Result<int>() == s.Length, "...")`, or take a `ReadOnlyMemory<T>`. Not modelled, and refused: `==` and `Equals` on a span or memory (and on a record holding a memory field: they compare where the items are held, not the items; compare the lengths and the items), a span made from an array (the array is mutable: VER002), `ToString()`, `SequenceEqual`, `IndexOf`, `foreach` over a `ReadOnlySpan<char>`, and the other `MemoryExtensions` members.
  - **`^k` and `a..b` (`System.Index` and `System.Range`):** on a `string`, an `ImmutableArray<T>`, an `ImmutableList<T>` (`^k` only: it has no `Slice`), a `ReadOnlySpan<T>` and a `ReadOnlyMemory<T>` (ranges only), the compiler writes `x[^k]` as `x[x.Length - k]` and `x[a..b]` as `x.Slice(a, b - a)` (`Substring` for a string); the prover models what it calls. An index `i` (an int from the start, or `^k` from the end) needs `0 <= i < Length` (`s[^0]` is one past the end and throws); a range needs `0 <= start <= end <= Length`, with each end counted from the start or from the end (`s[^3..]`, `s[1..^1]`, `s[..k]`, `s[..]`; an empty range at the end is fine). The member the compiler calls is the one the manifest lists, so the exceptions are the ones in [framework-members.md](framework-members.md); on .NET 8 to 10 an `ImmutableArray` range whose length is beyond what an array can hold throws `OutOfMemoryException` instead of `ArgumentOutOfRangeException`, which the proof treats the same way (a throw). An `Index` or `Range` value is modelled too (`Index i = ^2;`, `Range r = 1..^1;`, passed, returned or stored): `Value`, `IsFromEnd`, `GetOffset(length)`, `Index.Start`, `Index.End`, `Index.FromStart`, `Index.FromEnd`, `Range.Start`, `Range.End`, `Range.All`, `Equals`, and the conversion `Index i = k;` (`ArgumentOutOfRangeException` for a negative `k`, as for `^k` built as a value). `GetOffsetAndLength`, `ToString`, `GetHashCode` and the constructors are refused.
- **Sequence operations (#202):** on an `ImmutableArray<T>` or `ImmutableList<T>`, `Contains`, `IndexOf` and `LastIndexOf` (the first or last index of an equal item, or -1), `Remove(item)` (the first equal item, or nothing), `RemoveRange(index, count)`, `Slice(start, length)` / `GetRange(index, count)`, `Clear()` and `AddRange(items)` are modelled, and so are `ImmutableArray.CreateRange`, `ImmutableList.CreateRange`, `ToImmutableArray()` and `ToImmutableList()`. Items are compared as `EqualityComparer<T>.Default` compares them: `double.Equals` for a `double` (NaN is found, `-0.0` finds `0.0`), a record by its fields, a string by its characters; items compared by reference (a class, an immutable collection) or of a type parameter are refused with VER101, and so is an overload that takes a comparer. A range must lie within the sequence (`0 <= index`, `0 <= count`, `index + count <= length`, else `ArgumentOutOfRangeException`). A default `ImmutableArray` throws on its own members (except `Clear`, which returns `Empty`) and when it is passed as the items of `AddRange`, `CreateRange` or `ToImmutableList`; `ToImmutableArray()` of an `ImmutableArray` returns it as it is, even a default one. A member that takes a whole sequence (`AddRange`, `CreateRange`, the `To...` conversions) is modelled only when that sequence is an `ImmutableArray<T>` or `ImmutableList<T>` (VER006 for any other `IEnumerable<T>`). `IndexOf`, `LastIndexOf` and `Remove` inside the lambda of a LINQ query are refused (VER101); `Contains` is fine there.
- **Dictionaries and sets (#202):** `IsEmpty` and `Clear()` of `ImmutableDictionary<K, V>` and `ImmutableHashSet<T>` are modelled (`Clear` returns `Empty`), and so are `d.TryGetValue(k, out var v)` (true when the key is there; `v` is its value, or `default(V)`; the `out` argument must be a local or `_`, in code only), `d.GetValueOrDefault(k)` and `d.GetValueOrDefault(k, fallback)`, `d.SetItems(items)` (the items of another `ImmutableDictionary`; theirs win) and `d.RemoveRange(keys)` (an `ImmutableHashSet`, `ImmutableArray` or `ImmutableList` of keys; a key that is not there, null included, is skipped). The set algebra of `ImmutableHashSet<T>`, `Union`, `Intersect`, `Except`, `SymmetricExcept`, `IsSubsetOf`, `IsSupersetOf`, `IsProperSubsetOf`, `IsProperSupersetOf`, `Overlaps` and `SetEquals`, is modelled with another `ImmutableHashSet<T>` (any other argument is VER101). A null key (a string, a nullable, a record class) throws `ArgumentNullException`, as does a null argument. The members of a result are exact; its `Count` is known when one collection lies inside the other, when they share nothing, or (for `RemoveRange` with keys written out) key by key, and is otherwise only known not to be negative.
- **Stacks, queues and sorted collections (#202):** `ImmutableStack<T>` (`Push`, `Pop`, `Peek`, `Clear`, `IsEmpty`) and `ImmutableQueue<T>` (`Enqueue`, `Dequeue`, `Peek`, `Clear`, `IsEmpty`) are modelled: last in first out, first in first out. `Pop`, `Dequeue` and `Peek` of an empty one throw `InvalidOperationException`, so the prover asks you to show it is not empty (`Spec.Requires(!s.IsEmpty)`). `ImmutableSortedSet<T>` (`Count`, `IsEmpty`, `Contains`, `Add`, `Remove`, `Clear`, `Min`, `Max`, `TryGetValue`) and `ImmutableSortedDictionary<K, V>` (`Count`, `IsEmpty`, the indexer, `ContainsKey`, `Add`, `SetItem`, `Remove`, `Clear`, `TryGetValue`) are a set and a map, modelled only when the keys are of an integer type, `char`, `bool` or an enum, whose `Comparer<T>.Default` the model holds exactly; any other key type is refused with VER101 (a string compares by the current culture, a `double` puts NaN first). `Min` and `Max` are the least and greatest members, and `default(T)` for an empty set (they do not throw). Stacks, queues and the sorted collections compare by reference, which the model does not hold: `==` on a record holding one is refused.
- **More pure LINQ (#202):** over an `ImmutableArray<T>` or `ImmutableList<T>`, a query may also use `Take(n)`, `Skip(n)` (both clamp `n` to 0..`Count`), `Reverse()`, `Append(x)`, `Prepend(x)`, `Concat(other)`, `Zip(other)` (pairs, as many as the shorter has) and `Distinct()` (the first of equal items, compared as `Contains` compares), and end in `First`, `Last`, `Single` (each with or without a predicate, and their `OrDefault` forms), `ElementAt(i)`, `ElementAtOrDefault(i)`, `Min()`, `Max()` and `Sum()` (also with a selector), or be made into a sequence with `ToImmutableArray()`, `ToImmutableList()` or `CreateRange`. The prover asks for what each one needs: `First`, `Last`, `Min` and `Max` an item (`InvalidOperationException` otherwise; `Min`/`Max` over the integer types, `char` and enums only), `Single` exactly one and `SingleOrDefault` at most one, `ElementAt` an index inside the sequence. `Take`, `Skip`, `Reverse`, `Append`, `Prepend`, `Concat`, `Zip` and `ElementAt` must come before any `Where` or `Distinct` (VER101 otherwise). `Sum` over `int` or `long` is the value `Spec.Sum(0, xs.Length, i => xs[i])` states; it adds in order with checked arithmetic and throws `OverflowException` when any partial sum overflows (also when the total fits), so the prover checks every partial sum when the items are written out, and otherwise asks that every item be at most `int.MaxValue / Count` (`long.MaxValue / Count`) in size. A filtered query made into a sequence (`xs.Where(p).ToImmutableList()`) is known to hold exactly the items that pass the filter (its `Count` is the query's `Count()`), not their order. `ImmutableList<T>.Reverse()` is modelled too.
- **`x!` does not hide null (#202):** a local declared nullable (`ImmutableList<int>? l`) may still be null where it is read as `l!`, so `l!.Count` and passing `l!` to a member that throws for null need `l` proved non-null. Before #202 the null-forgiving operator turned the check off for a collection local.
- **Immutable collections compare by reference (#131):** an `ImmutableList<T>`, `ImmutableDictionary<K, V>` or `ImmutableHashSet<T>` is equal only to the same object, so a record holding one compares it that way too. The model gives each such collection an identity: a value passed along (a parameter, a field, a `with` copy, `Empty`) keeps it, and every collection an operation builds (`Add`, `SetItem`, `Remove`, `Create(...)`, `[a, b]`) gets a new one, which is not known to differ from the receiver's (.NET returns the receiver from some operations that change nothing). So `result.Board == board` is proved when the method returns the `board` it was given, and two collections built apart with the same items are not known to be equal. Before #131 they were compared by their items, which proved `new Bag(list.Add(1)) == new Bag(list.Add(1))`. `==` and `Equals` on the collection itself are still refused, and a record holding any other immutable collection type (`ImmutableSortedSet<T>`, ...) cannot be compared (VER101).
- **Conditional Contracts & Index Quantifiers (`Spec.Implies`, `Spec.EnsuresWhen`, `Spec.RequiresWhen`, `Spec.ForAll`, `Spec.Exists`):** Express conditional rules directly without `!cond || ...` boilerplate via `Spec.Implies(antecedent, consequent)`, `Spec.RequiresWhen(cond, req, because)`, and `Spec.EnsuresWhen<T>(cond, r => ..., because)` (or `Spec.EnsuresWhen(cond, post, because)`). State index-relational sequence properties directly with bounded quantifiers `Spec.ForAll(startInclusive, endExclusive, i => ...)` and `Spec.Exists(startInclusive, endExclusive, i => ...)`, including order-preservation proofs across `ImmutableArray<T>` / `ImmutableList<T>` `RemoveAt` and `Insert`. For totals, `Spec.Sum(startInclusive, endExclusive, k => ...)` (see Totals, above).
- **Pure LINQ over Immutable Sequences & `[NonDefault]`:** `Any`, `All`, `Count`, `Where`, `Select`, and `GroupBy` uniqueness predicates (e.g. `items.GroupBy(i => i.CategoryId).Any(g => g.Count() > 1)` or `.All(g => g.Count() == 1)`) over `ImmutableList<T>` and `ImmutableArray<T>` lower to quantified Z3 array formulas. A source that may be null (`ImmutableList<int>? xs`) must be checked for null first, as for a member access, because `Enumerable`'s methods throw for a null source. `GroupBy` compares keys as .NET's default comparer does: two `DateTimeOffset` keys at the same instant are one key whatever their offsets, and a key that is compared by reference (an `ImmutableArray<T>`, an `ImmutableList<T>`, a class) is refused with VER101. An `IReadOnlyList<T>` or `IImmutableList<T>` that is a parameter, field or call result may be any implementation (a mutable list, or a hand-written one whose reads differ), so reading it (`Count`, an index, a query, `foreach`, `Add`) is refused with VER101; take an `ImmutableList<T>` or `ImmutableArray<T>` instead. An `ImmutableList<T>` assigned to an `IReadOnlyList<T>` local keeps its model. Before #152 both were modelled as immutable sequences, so `xs[0] - xs[0] == 0` was proved for a list that returns a new value on each read. `ImmutableArray<T>` models `IsDefault` distinctly from `Empty`, requiring non-default arrays on reads, `Add`/`SetItem`/`RemoveAt`/`Insert`, and LINQ queries. Eliminate repeated `!arr.IsDefault` boilerplate by annotating parameters, fields/properties, or returns with `[NonDefault]` (or enabling project-wide `<VerifiableNonDefaultImmutableArrays>true</VerifiableNonDefaultImmutableArrays>` / `.editorconfig` `verifiable.non_default_immutable_arrays = true`), which assumes incoming arrays are initialized and verifies call sites, constructors, and returns never supply `default(ImmutableArray<T>)`.
- **Decimal Rounding & Pure Calendar Arithmetic:** `decimal.Round` / `Math.Round` (constant scale `0..28`, all `MidpointRounding` modes), `decimal.Truncate`, `decimal.Floor`, and `decimal.Ceiling` use exact linear integer/real constraints. Pure deterministic `DateOnly`, `DateTime`, `DateTimeOffset`, and `TimeSpan` operations (`AddDays`, `AddHours`, `AddMinutes`, `AddSeconds`, `AddMilliseconds`, `AddTicks`, `DayNumber`, `DayOfWeek`, `TotalSeconds`/`TotalHours`/`TotalDays`, subtraction, comparisons) are verified with automatic calendar-range and overflow checks. A constant fractional count (`AddSeconds(0.00015)`) is turned into ticks with the same double arithmetic .NET uses (`DateTime.AddX` and `TimeSpan.FromX` differ by up to a tick, and both truncate); a count that is not a constant integer is rejected. `Equals(object)` and `CompareTo(object)` are modelled for a boxed value of the same type or `null` (a boxed value of another type is never equal; `CompareTo` with another type throws, so it is rejected with VER101), and overloads the model does not cover, such as the .NET 9 `TimeSpan.FromSeconds(long, long, long)` with extra arguments, are rejected with VER101, while ambient clock reads (`Now`, `UtcNow`, `Today`) continue to fail with `VER004`.
- **Calendar types, the Gregorian parts (#200):** `TimeOnly` is a time of day in ticks (0 to one day less a tick): its constructors, `MinValue`, `MaxValue`, `Ticks`, `Hour` to `Nanosecond`, `Add`, `AddHours` and `AddMinutes` (they wrap around midnight), `IsBetween` (start included, end excluded, wrapping when the start is after the end), `FromTimeSpan`, `ToTimeSpan`, `FromDateTime`, `CompareTo` and `-` (always 0 to one day: `01:00 - 02:00` is 23 hours) are modelled. `AddHours(n)` and `AddMinutes(n)` are exact for an integral `n` up to about 250,000 hours or 15,000,000 minutes; past that .NET's double product rounds, and past the range of a long the runtimes differ (.NET 8 on x64 and .NET 9+ give different times), so the result is only known to be some time of day. `Year`, `Month`, `Day`, `DayOfYear` of `DateOnly`, `DateTime` and `DateTimeOffset`, and `Hour`, `Minute`, `Second`, `Millisecond`, `Microsecond`, `Nanosecond` of the last two, follow the proleptic Gregorian calendar (1900 is not a leap year, 2000 is); a `DateTimeOffset`'s parts are those of its clock time (`DateTime`), not of `UtcDateTime`. `AddMonths` and `AddYears` clamp the day to the new month (January 31 plus a month is February 28 or 29; February 29 plus a year is February 28) and must keep the year in 1..9999. `DateTime.IsLeapYear(y)` and `DateTime.DaysInMonth(y, m)` need a year in 1..9999 and a month in 1..12. The date constructors take any values: the year must be 1..9999, the month 1..12, the day within the month, the hour 0..23, the minute and second 0..59 (a second of 60 is refused too: .NET accepts it only on Windows with leap seconds turned on), all `ArgumentOutOfRangeException`. `DateOnly.FromDateTime`, `DateOnly.ToDateTime(TimeOnly)`, `DateTimeOffset.UtcDateTime`, `DateTime` (the clock time), `ToOffset`, `FromUnixTimeSeconds` and `FromUnixTimeMilliseconds` are modelled; a `DateTimeOffset` built from a clock time and an offset (`new DateTimeOffset(ticks, offset)`, `(y, m, d, h, min, s, offset)`, `ToOffset`) needs an offset of whole minutes (`ArgumentException`) within -14:00..+14:00, and a UTC time (clock time minus offset) in the `DateTime` range. The model of `DateTime` has no `Kind`: `DateTime` equality and ordering ignore it, and nothing modelled reads it (`ToDateTime` and `DateTime` give `Unspecified`, `UtcDateTime` gives `Utc`); the members that depend on it or on the machine's time zone stay refused (`VER006`): `Kind`, `SpecifyKind`, `LocalDateTime`, `ToLocalTime`, `ToUniversalTime`, `new DateTimeOffset(DateTime[, offset])` and the conversion of a `DateTime` to a `DateTimeOffset`, as do the clocks (`Now`, `UtcNow`, `Today`, `VER004`). `TimeSpan` adds `Microseconds`, `Nanoseconds`, `TotalMicroseconds`, `TotalNanoseconds`, `FromMicroseconds`, `Multiply`, `Divide` (as `*` and `/`; `t1 / t2` of two TimeSpans is a double, infinity or NaN for a zero divisor) and the .NET 9 multi-part `FromDays(d, h, min, s, ms, us)`, `FromHours(...)`, `FromMinutes(...)`, `FromSeconds(...)` and `FromMilliseconds(ms, us)`, which sum their parts exactly and throw `ArgumentOutOfRangeException` when the total is beyond +-`long.MaxValue / 10` microseconds (they exist only in .NET 9 and later, so code built for .NET 8 cannot call them). The calendar is checked against the CLR by `TranslationValidationCalendarProperties`, and each fact on .NET 8, 9, 10 and 11. Before #200, `TimeOnly - TimeOnly` was plain subtraction (so `a - b == -(b - a)` was proved), and `t1 / t2` of two TimeSpans was integer division.

### Integer overflow

`[Verifiable]` code is sound by default, so `int`, `uint`, `long` and `ulong` arithmetic must not overflow. Z3 models these types with their real 32- and 64-bit ranges, assumes every input (parameter, field or property read, call result) is a value of its type, and checks every `+`, `-`, `*`, unary `-`, `Math.Abs` and `MinValue / -1` for overflow. A method that can overflow is rejected with a `VER102` `Overflow` counterexample; bound the inputs with `Spec.Requires` to fix it:

```csharp
public static int Next(int x)
{
    Spec.Requires(x >= 0 && x <= 1000, "Small inputs only.");   // without this bound: VER102 Overflow at x = int.MaxValue
    Spec.Ensures<int>(r => r > x, "The successor is bigger.");
    return x + 1;
}
```

Wrap-around is allowed only when you say so:

- `unchecked(...)` or `unchecked { }` around an expression lets just that arithmetic wrap, and the prover models the wrapped result (so `unchecked(x + 1) > x` is *not* provable).
- `[UncheckedArithmetic]` (on assembly, type or method) lets all `int`/`long`/`uint`/`ulong` arithmetic in the scope wrap in the same way, as a default C# build does. Proofs stay sound because the wrapped value is what the prover reasons about; it just does not require that overflow never happens. Use it for hashes, checksums and ring-buffer indices.
- `[CheckedArithmetic]` (on assembly, type or method) restores the default inside an `[UncheckedArithmetic]` scope, and models integers as bit-vectors, which is the most precise model and the slowest to prove.
- A `checked(...)` expression or block must never overflow, even inside an `[UncheckedArithmetic]` scope, because there C# throws.
- Collection sizes and indexes (`Length`, `Count`, a LINQ `Count`, the index of `xs[i]`, `Insert`, `RemoveAt`, `SetItem`) are the same `int` as the rest of the method in every mode. A size is 0..`int.MaxValue`, and an `ImmutableArray<T>`'s `Length` is at most `Array.MaxLength` (0x7FFFFFC7), so `xs.Length + 1` never overflows; a list's `Count + 1` and the sum of two sizes are checked. Before #184, `[CheckedArithmetic]` code that read a size made Z3 reject the query (`VER103`, "Sorts Int and (_ BitVec 32) are incompatible").
- The nearest attribute wins: method, then enclosing types, then the assembly.
- A value the method reads (a field, a property, a call's result, an array element) is a real value of its type, so the prover assumes it is in its type's range, but only on the path where it is read: `int.Abs(x)` read where `x != int.MinValue` says nothing about a path where `x == int.MinValue` (before #149 it ruled that path out). The results of `Math` and of the numeric types' own static methods (`int.Abs`, `long.Clamp`, ...) are never assumed in range, as their overflow checks decide that. The same holds for the length bound of a string under `[CheckedArithmetic]`.
- `MinValue / -1`, `MinValue % -1`, `Math.Abs(MinValue)` and `Math.DivRem(MinValue, -1)` (and `int.DivRem`, `long.DivRem`) throw `OverflowException` in every mode, so they are always checked. `Math.DivRem(a, b)`, `int.DivRem(a, b)` and `long.DivRem(a, b)` also need `b != 0`, and their tuple result is `(a / b, a % b)`; `Math.DivRem(a, b, out rem)` (with a local variable, `out var rem`, or `out _`) returns `a / b` and binds `rem` to `a % b`. For narrow two-argument `Math.DivRem` overloads (`byte`, `short`, ...) the obligations are checked and the tuple result is unconstrained.
- `decimal` `+`, `-`, `*` and `/` (and `decimal.Add`, `Subtract`, `Multiply`, `Divide`) throw `OverflowException` when the result is outside `decimal.MinValue..MaxValue`, whatever the arithmetic mode (`unchecked` does not apply to `decimal`). The prover requires the exact result to be within that range, so `d + 1m` needs `d < decimal.MaxValue`, and `d / e` with a tiny `e` is rejected unless bounded. This is slightly stricter than C# right at the edge (a result a hair above `MaxValue` can round back and not throw); it never accepts a run that throws.
- Enum arithmetic (`e + 1`, `e - 1`, `e++`, `e - e2`) is done in the enum's underlying type: a `byte`-based enum goes from 255 to 0 in an unchecked scope, and in a checked scope or default mode that wrap is an `Overflow` refutation, exactly like `byte` arithmetic. Every enum input is assumed to be within its underlying type's range.

Contracts follow the same rules. A `Spec.Requires`, `Spec.Ensures`, `Spec.LoopInvariant`, `Spec.Decreases` measure, or the bounds and body of `Spec.ForAll` / `Spec.Exists` is evaluated as ordinary C# at run time, so its `+ - * -x` on `int`, `uint`, `long`, `ulong`, `Int128` and `UInt128` is checked like code arithmetic, in the mode of the enclosing method or type:

- Default mode: each such operation must be shown not to overflow, under the conditions where it is evaluated (`a && b` only evaluates `b` when `a` holds, so `x <= 1000 && x + x >= 0` is fine). A `Requires` of the method itself is checked under the clauses before it; a callee's `Requires` is checked at each call; an `Ensures` is checked at each return. A failure is a `VER102` `Overflow` on the contract.
- `[UncheckedArithmetic]`: the contract wraps like the code, and the prover reasons about the wrapped value.
- `[CheckedArithmetic]`: bit-vectors, as for code.
- A quantifier variable `Spec.ForAll(lo, hi, i => ...)` is an `int` in `[lo, hi)`, and its body is checked the same way. So is the term of `Spec.Sum`; the sum itself must fit its type in every mode (see Totals, above).
- A contract is always read in the mode of the code it is written in, wherever it is used: a callee's `Spec.Requires` and `Spec.Ensures`, a type's `IsValid` or `[Invariant]`, and a computed property or helper body that is followed into the caller. So the postcondition `r == a + b` of an `[UncheckedArithmetic]` method wraps in a default-mode caller too, and gives nothing like `r >= 0` for non-negative `a` and `b` (before #149 the caller's mode was used).

```csharp
Spec.Requires(x >= 0 && x <= 1000, "Small inputs only.");   // without the bound: VER102 on `x + 1`
Spec.Ensures<int>(r => r == x + 1, "The successor.");
```

### Integer widths, casts and bit operations

The prover gives each integer type the meaning C# gives it:

- `~ & | ^ << >>` (and `>>>`) work on `int`, `uint`, `long`, `ulong` and on enums by their underlying type. A shift count is masked to 5 or 6 bits, `>>` is arithmetic on a signed type and logical on an unsigned one. Under `[CheckedArithmetic]`, `int` and `long` are bit-vectors and use the bit-vector operators directly. Otherwise the operands are converted to a bit-vector of the type's width and back; `x & 0xFF`, `x & 1` and a shift by a constant are plain arithmetic. Facts about the bits of unknown operands (`x ^ y ^ y == x`) can make Z3 answer `unknown` (`VER103`) in that mode; bounding the operands, or `[CheckedArithmetic]`, helps.
- An unchecked narrowing cast keeps the low bits: `(byte)300` is 44, `(sbyte)200` is -56, `(int)` of a `long` wraps, and `(uint)-1` is `uint.MaxValue`. Inside `checked(...)` the value must fit and the prover checks it. A `decimal` (or `double`) cast to an integer truncates toward zero, and a `decimal` that does not fit throws. A cast to an enum is a cast to its underlying type, with the same checks: `(Level)1000m` throws for a `byte`-based enum. For `double` and `float` casts, see [Floating point and decimal](#floating-point-and-decimal).
- Tuple `==` and `!=` compare element by element with each element's own `==`, nested tuples included. So `(d, 1) == (d, 1)` is false when `d` is NaN, and `(0.0, 1) == (-0.0, 1)` is true.
- `byte`, `sbyte`, `short`, `ushort` and `char` arithmetic is done in `int`, and `b += 1`, `b++` and `b <<= 1` convert the result back to the narrow type, as C# does. In the default mode the conversion must not lose bits (an `Overflow` refutation, like `int` arithmetic); `unchecked(...)` and `[UncheckedArithmetic]` let it wrap.
- Integer bit utilities (#199) are modelled exactly, on the bits of the operand: `BitOperations.PopCount`, `LeadingZeroCount`, `TrailingZeroCount`, `RotateLeft`, `RotateRight`, `Log2`, `IsPow2` and `RoundUpToPowerOf2`, and the same helpers on `int`, `uint`, `long`, `ulong`, `nint` and `nuint` (`int.PopCount(x)`, `ulong.RotateLeft(x, k)`, ...), with `IsEvenInteger`, `IsOddInteger` and `CopySign`. A negative `int` counts its two's-complement bits; `LeadingZeroCount(0)` and `TrailingZeroCount(0)` are the width (32 or 64; for `nint` and `nuint` both are checked); `BitOperations.Log2(0)` and `uint.Log2(0)` are 0; a rotation offset counts modulo the width, a negative one rotating the other way; `IsPow2` is false for `int.MinValue`. `RoundUpToPowerOf2(0)` is 0, and a value above the largest power of two of its width (`2^31` for `uint`) wraps to 0, so `r >= x` does not hold for it. Two throw and are checked: `int.Log2`, `long.Log2` and `nint.Log2` need a non-negative argument, and `CopySign(MinValue, sign)` needs a negative `sign` (`OverflowException`). A caution about `Log2`: a negative argument that the JIT can see as a constant throws `InvalidProgramException` on .NET 8 to 11 instead of `ArgumentOutOfRangeException`; either way it throws, and the check is the same. `Math.BigMul` (and `int.BigMul`, `uint.BigMul`, `long.BigMul`, `ulong.BigMul`) is the exact product: `long` and `ulong` for `int` and `uint` operands, `Int128` and `UInt128` for `long` and `ulong`, and with `out low` the high half is returned (signed for `long`) and the low half bound to `low` (a local or `_`). A rotate of two compile-time constants on a 32-bit operand (`int`, `uint`, `nint`, `nuint`, `BitOperations.RotateLeft(uint, int)`) is refused (`VER101`): the .NET 8-11 JIT folds it into a constant that is not sign-extended (dotnet/runtime#135814, fixed only in .NET 12), so a later division or comparison with it is wrong in optimized code; write the constant instead (`long` and `ulong` are not affected). Not modelled (`VER006`): `BitOperations.Crc32C` (a table-driven checksum), the `BigMul` of `nint` and `nuint`, and these helpers on the types narrower than `int`.
- `Math.Clamp` and `Math.Sign` are modelled (`Math.Clamp` throws when `min > max`, so that is checked). `Math.Sign` of a `double` or `float` throws `ArithmeticException` on NaN, so its argument must be shown not to be NaN.
- `Int128` and `UInt128` (#194) are integers in their range, like `long` and `ulong`, with the same rules: `+ - * ++ --` and unary `-` must not overflow in the default mode, wrap modulo 2^128 under `unchecked(...)` and `[UncheckedArithmetic]`, and throw inside `checked(...)` (so `-x` of a `UInt128` throws for every `x` but 0). `/` and `%` need a non-zero divisor, and `Int128.MinValue / -1` and `% -1` throw `OverflowException` checked or not. `& |`, the comparisons, `Equals(T)`, `MaxValue`, `MinValue`, `Zero`, `One` and `NegativeOne` are modelled. A conversion to another integer type keeps the low bits (`checked`, the value must fit); to and from `nint` and `nuint` this holds at each width of the process (`checked((nint)x)` of a value past `int` throws in a 32-bit process), and a `nint` widens sign-extended, a `nuint` zero-extended. `(Int128)d` of a `double` or `float` truncates toward zero and saturates (NaN is 0, a value below the range is `MinValue`, above it `MaxValue`); `checked`, NaN and a value out of range throw, and for `UInt128` so does every negative value, `-0.5` included (`-0.0` does not). `(double)x` is `x` rounded to nearest, except for a size in [2^88, 2^104), where .NET 8 and 9 give another (nearby) double than .NET 10 and 11, so the prover only knows it is a finite double of `x`'s sign within 2^77 of `x`; `(float)x` is `(float)(double)x` on every runtime, rounded twice, so it can differ from `(float)` of the same value as a `long`. `(decimal)x` throws past `decimal.MaxValue` in size, and `(UInt128)m` of a `decimal` throws for `m <= -1`. Z3 decides a conversion to `double` or `float` of a known value at once, but a fact about the conversion of an unknown value (even a bounded one) costs it about as much as for `long`, and may come back `unknown` (`VER103`). Not modelled (`VER006`): `^`, `~`, the shifts, the static methods (`Abs`, `Max`, `DivRem`, `Parse`, ...), `ToString`, `CompareTo`, the constructors, and the conversions to and from `Half`. Lifted operators on `Int128?` and a conversion to `Int128` inside `??` (`n ?? 0`; write `n ?? Int128.Zero`) are refused with `VER101`.
- `BigInteger` has no model: its operators would be read as plain integer arithmetic. Using it anywhere in a `[Verifiable]` cage (a parameter, a field, a local, an expression) is `VER006`. Convert to `int`, `long`, `Int128` or `decimal` at an `[Unverifiable]` boundary.
- A division inside a contract (a `Spec.Ensures`, a callee's `Spec.Requires` at a call, a loop invariant) has the same divisor check as in code, because evaluating the contract at run time throws too.

### `nint` and `nuint`

`nint` and `nuint` are 32 bits in a 32-bit process and 64 bits in a 64-bit one (#194). An AnyCPU assembly (the default) runs in either, so a proof about them holds at both widths: the prover checks each method once for both, and code that is right in a 64-bit process but overflows, wraps or throws in a 32-bit one is refuted. The message says which: `Arithmetic overflow check (Add) (in a 32-bit process)`, or `in a 32-bit process` in the counterexample.

- Their arithmetic, comparisons, `~ & | ^ << >>`, `-x`, `++`, `op=` and conversions are those of the width. The shift count is masked to 5 bits in a 32-bit process and to 6 in a 64-bit one, so `(nint)1 << 40` is 256 there. In the default mode `x + 1` must not overflow at either width, so `Spec.Requires(x < nint.MaxValue)` (or `x <= int.MaxValue - 1`) is what makes it prove; `unchecked` and `[UncheckedArithmetic]` wrap at the width.
- `nint.MaxValue`, `nint.MinValue`, `nuint.MaxValue`, `nuint.MinValue` and `nint.Size` are the process's: `nint.MaxValue >= int.MaxValue` proves, `nint.MaxValue == long.MaxValue` does not. They are properties, not constants.
- A value read from outside (a parameter, a field, a call's result) is in the range of the width: `long l = n;` gives `l >= nint.MinValue`, but not `l >= int.MinValue`.
- Conversions follow the IL C# emits: `int` to `nint` and `nint` to `long` keep the value; `(nint)someLong`, `(int)n`, `(nuint)someInt` and `(nint)someUInt` keep the low bits of the width unchecked and must fit checked. `(nint)decimal` goes through `long` (`(nuint)decimal` through `ulong`), so it throws outside `long` in every mode, and unchecked a 32-bit process then keeps the low 32 bits. A `double` that does not fit gives an unspecified value unchecked, as for the other integer types.
- `Math.Abs`, `Clamp`, `Max`, `Min` and `Sign` are modelled. `Math.Abs(nint.MinValue)` throws, so `Spec.Requires(a > nint.MinValue)` is needed (`a > long.MinValue` is not enough: it allows `int.MinValue` in a 32-bit process); `Math.Clamp` throws when `min > max`. `nint.MinValue / -1` throws in every mode.
- `Math.DivRem` and the static `nint.DivRem` and `nuint.DivRem` return the quotient and remainder of `/` and `%`, with the same obligations: a non-zero divisor, and for `nint` not `MinValue / -1` (which throws `OverflowException` at the process's width). The instance `Equals(nint)` and `Equals(nuint)` are value equality, the same as `==`.
- An assembly built for one platform (`<PlatformTarget>` x64 or ARM64; x86 or ARM) only loads in that kind of process, so only that width is checked. The prover reads it from the compilation (`Platform`); `AnyCPU` and `AnyCPU32BitPreferred` mean both.
- Not modelled, so refused: the other members of `IntPtr` and `UIntPtr` (`ToString`, `Parse`, `IntPtr.Zero`, `new IntPtr(n)`, `IntPtr.Add`, the generic math statics such as `nint.Abs` and `nint.CreateChecked`), pointers, `Spec.Sum` over `nint`, a compound assignment that mixes `nint` with a wider operand (`n += someLong`: write `n += (nint)someLong`), and lifted arithmetic on `nint?` (as for `int?`).

### Floating point and decimal

`double` and `float` are IEEE 754 binary64 and binary32 values, as in .NET (#127, #143). The prover uses Z3's floating-point theory, so it knows what C# computes, not what the same formula would give on real numbers:

- **Rounding.** Every `+ - * /` rounds to the nearest value of its type (ties to even), one operation at a time. `float` arithmetic rounds to `float` after each step, as .NET does. So `0.1 + 0.2 == 0.3` is false, `16777216f + 1f` is `16777216f`, and `(a + b) - b == a` is not provable. A literal is the exact `double` the compiler made of it.
- **NaN, infinities, signed zero.** A `double` input can be NaN, `+Infinity`, `-Infinity` or `-0.0`. `==` and `<`, `<=`, `>`, `>=` are IEEE comparisons: false whenever either side is NaN, so `x == x` and `x < 0 || x >= 0` are not provable for an unknown `x`, and `!(x < y)` does not mean `x >= y`. `-0.0 == 0.0` is true, but `1.0 / -0.0` is `-Infinity`. Division by zero does not throw: it gives an infinity or NaN. A precondition such as `x >= 0.0` (which NaN fails) or `!double.IsNaN(x)` rules NaN out.
- **Equals and CompareTo.** `x.Equals(y)` is `==` except that NaN equals NaN; record and tuple `Equals`, and record `==`, use it for their `double` fields. `x.CompareTo(y)` puts NaN below every number and equal to itself. `Equals(object)` and `CompareTo(object)` on a `double` are `VER101`. A struct (not a record struct) with a `double` or `float` field cannot be compared (`VER101`): its default `Equals` is not known to compare them the same way on every runtime. Looking keys up in a dictionary keyed by, or a set of, a type holding a `double` or `float` is `VER101`: .NET finds `0.0` under `-0.0`, the model would not (`GroupBy` on such a key is fine: it uses `Equals`).
- **Members.** `double.IsNaN`, `IsInfinity`, `IsPositiveInfinity`, `IsNegativeInfinity`, `IsFinite`, `IsNegative`, `IsNormal`, `IsSubnormal`, and `Math`/`MathF`/`double`/`float` `Abs`, `Min`, `Max` (NaN wins, and `-0.0` is below `0.0`), `Clamp`, `Sign`, `Floor`, `Ceiling`, `Truncate`, `Round` (one argument, or with a constant `MidpointRounding`) and `FusedMultiplyAdd` are exact. `Sqrt` is exact for a constant argument; otherwise only what IEEE guarantees is known (NaN for NaN or a negative argument, the same zero for ±0, +∞ for +∞, a positive finite result for a positive finite argument, no larger than the argument from 1 up and no smaller below 1), because Z3's exact square root is too slow to decide in time. `x % y` is known only by its sign and size (Z3 rarely decides the exact remainder). `CopySign`, `ScaleB`, `ILogB`, `MaxNumber`, `MinNumber`, `BitIncrement` and `BitDecrement` are exact too (see below), and `Math.Round(x, digits)` is bounded; the math library functions (`Exp`, `Pow`, `Sin`, ...) are described in the next item. `double.Parse` and the members not listed are not trusted (`VER006`); call them at an `[Unverifiable]` boundary. `TimeSpan.TotalDays` and the other totals are `(double)Ticks / TicksPerUnit`, and `TotalMilliseconds` is clamped as .NET clamps it.
- **The math library (#199).** `Math`, `MathF`, `double` and `float` `Exp`, `Log`, `Log2`, `Log10`, `Pow`, `Cbrt`, `Hypot`, `Sin`, `Cos`, `Tan`, `Asin`, `Acos`, `Atan`, `Atan2`, `Sinh`, `Cosh` and `Tanh` call the C library of the machine (glibc, the Windows CRT, Apple's libm), whose results differ by units in the last place between platforms and versions and are not always the correctly rounded value (glibc's `Tanh` of a tiny `x` is the next double above `x`; its `Cbrt(0.9999999999999998)` is above 1). So **no call is computed, not even with constant arguments**: `Math.Exp(1.0) == Math.E` and `Math.Pow(2.0, 10.0) == 1024.0` are not provable, and two calls with the same argument are not known to be equal. Each call is an unknown value of which only this is stated: the results C (Annex F) and IEEE 754 fix exactly (NaN in, NaN out; `Exp(0) == 1`; `Log(1) == 0`; `Log(0) == -Infinity`; `Pow(x, 0) == 1` even for NaN; `Sin(±0) == ±0`; `Atan2(-0.0, -1.0)` is negative; `Hypot(Infinity, NaN)` is `Infinity`; `Tanh(Infinity) == 1`; ...), where the result is NaN, its sign, and ranges kept away from the exact bound by a margin of many units in the last place: `Sin`, `Cos` and `Tanh` stay in `[-1, 1]`, `Atan` in `[-1.5708, 1.5708]`, `Atan2` in `[-3.1416, 3.1416]` (so `r <= Math.PI` is not provable: another platform may return the double above pi), `Exp(x) >= 1` only from `x >= 1e-6`, `Log(x) > 0` only from `x >= 1 + 1e-6`, `Exp` is finite up to `x <= 709` (88 for `float`). Write the contract with those facts, or with a margin of your own. The functions are not allowed inside `Spec.ForAll`, `Spec.Exists`, `Spec.Sum` or a LINQ lambda (`VER101`: compute the value in a local first). The same bound is checked at run time by `FloatMathPlatformFactsTests` on every platform CI runs.
- **Exact members (#199).** `Math.CopySign(x, y)` is the size of `x` with the sign bit of `y` (a NaN `y` has a sign bit too, which the prover does not know: either sign; `double.NaN` itself is negative), `ScaleB(x, n)` is `x * 2^n` rounded once (subnormals and overflow included), `ILogB(x)` is the exponent (`int.MaxValue` for NaN and the infinities, `int.MinValue` for zero), `double.MaxNumber` and `MinNumber` return the number when the other is NaN (and `+0.0` is above `-0.0`), and `BitIncrement` and `BitDecrement` step to the neighbouring value (`BitIncrement(+Infinity)` stays `+Infinity`, `BitIncrement(0.0)` is `double.Epsilon`).
- **`Math.Round(x, digits)` and `Round(x, digits, mode)` (#199).** With `0` digits it is `Round(x, mode)`, exact. With 1 to 15 digits (1 to 6 for `float`; .NET 8 to 10 throw above) and a constant digit count and mode, the result is a value within `u * (1 + 2^-52) + 2^-51 * |x|` of `x`, where `u` is `10^-digits` (half that for `ToEven` and `AwayFromZero`), with the sign of `x`, NaN, infinities and zeros kept. It is not exact because .NET 11 rounds the exact binary value of `x` while .NET 8 to 10 multiply by `10^digits`, round and divide, so they differ in the last digit for about one number in seven (`Math.Round(18.826, 5, MidpointRounding.ToPositiveInfinity)` is `18.826` on one and `18.82601` on the other). So `Math.Round(x, 2)` is proved to lie within a cent of `x` (`r - x <= 0.0051`), not to be a multiple of `0.01`. A digit count that is not a constant, or above the limit, is `VER006`.
- **Casts.** An integer converted to `double` or `float` rounds to nearest (exact for `int` to `double`; a `long` past 2^53 or an `int` past 2^24 to `float` rounds). `float` to `double` is exact; `double` to `float` rounds. A `double` or `float` cast to an integer type truncates toward zero; in a `checked` context NaN, the infinities and values out of range throw `OverflowException`, which is checked; unchecked, the result of those is unspecified (it differs between .NET versions), so nothing is assumed about it. `(decimal)d` throws for NaN, the infinities and values beyond `decimal.MaxValue` in size, which is checked; its value keeps the sign of `d` (zero for zero) and is within about 15 significant digits (7 for `float`) of it, which is all the prover knows: .NET 8 to 10 round to 15 (7) digits, .NET 11 converts almost exactly, so a contract may rely on neither. `(double)m` and `(float)m` are within a few units in the last place of `m`.
- **Cost.** Floating-point proofs are bit-level and slower than integer ones. Conversions between `long` and `double`, and `TimeSpan` totals of a span that is not a constant, can time out (`VER103`). Code with no `double` or `float` is unaffected.
- **`System.Half` (#194).** `Half` is IEEE 754 binary16 (11 significant bits, largest finite value 65504, smallest subnormal 2^-24), with NaN, the infinities and `-0`. `+ - * /` round once to the nearest `Half` (ties to even): .NET computes them in `float` and rounds back, which gives the same result. So `(Half)2048f + (Half)1f` is `2048` (the spacing is 2 there) and `h++` stops counting at 2048. A result of 65520 or more in size is an infinity. `%` is exact (fmod) and known by its sign and size, as for `double`. `++`, `--`, `+=`, unary `-` and `+` are modelled. The comparisons are IEEE comparisons; `Equals(Half)` says NaN equals NaN and `CompareTo(Half)` puts NaN below every number, as for `double`. Conversions: from `double`, `float` and every integer type (and `char`) a `Half` is rounded once to nearest, overflowing to infinity at 65520 (a `double` is not rounded through `float`); to `double` and `float` it is exact. To an integer type it truncates toward zero; `checked((int)h)` (and the other checked conversions) throws `OverflowException` for NaN, the infinities and values out of range, which is checked, and unchecked the result of those is unspecified. `(decimal)h` is `(decimal)(float)h` on every runtime (and throws for NaN and the infinities). `(Half)m` of a `decimal` differs between runtimes (.NET 8 to 10 go through `float`, .NET 11 rounds `m` itself), so only what is true of both is known: never NaN, the sign of `m`, and between the roundings of `m` minus and plus `|m| / 2^22` (a decimal with few digits, such as `1.5m`, converts exactly). C# has no `Half` literal: write `(Half)1.5f` or `(Half)0.1`. The static members of `Half` (`Half.IsNaN`, `Half.MaxValue`, `Half.Abs`, ...) are not modelled yet (`VER006`): test NaN with `h != h`. The conversions with `Int128`, `UInt128`, `nint` and `nuint` are modelled too: to `Half` rounded once (infinity from 65520 up); `(Int128)h` and `(UInt128)h` are `(Int128)(double)h` (unchecked, NaN is 0 and the infinities saturate; checked, NaN, the infinities and, for `UInt128`, every negative value but `-0` throw, even `-0.5`); `(nint)h` and `(nuint)h` truncate as for `long` and `ulong` at both widths (checked, `(nuint)(-0.5)` is 0 and does not throw). A `Half` parameter, field or record member is fine; a record compares its `Half` fields with `Equals`.

`decimal` is a number in the prover, and its arithmetic rounds as .NET's does:

- **The result rounds.** .NET keeps at most 28 decimal places and 96 bits of digits, so `1e-20m * 1e-20m` is `0m`, `1m / 3m * 3m` is `0.9999999999999999999999999999m`, and `10000000000m + 0.0000000000000000000000000001m` is `10000000000m` (#163): `a + b > a` does not follow from `b > 0m`.
- **When it is exact.** The prover knows the size and number of decimal places of literals, converted integers (`(decimal)count`), the exact results of those, and of a parameter that the method's `Spec.Requires` bounds on both sides and fixes to `d` places with `decimal.Round(x, d) == x` (also through a helper such as `HasTwoDecimalPlaces(x)`). A sum, difference or product of such values that certainly fits 96 bits at its scale is exact: `quantity * 0.5m`, `count + 0.25m`, and the sum of two amounts with two decimal places each below 10^9. Money values with a few decimal places never round in practice, so say so in the precondition when a proof needs the exact sum.
- **Otherwise** the result is unknown except for what holds of every rounding: it is never on the other side of zero, of an operand, or of a decimal the method compares than the exact result (so `a + b >= a` for `b >= 0m`, `price * quantity >= price` for `quantity >= 1`, `x / 3m <= x` for `x >= 0`, and a loop invariant `total <= 1000m * i` survives `total += x` with `x <= 1000m`), `+` and `-` are within 0.5 of the exact result and `*` and `/` between its floor and ceiling, two results of the same operation are in the same order as their exact values, and the same expression always rounds the same way (a contract `r == a + b` matches code `a + b`, and `r == b + a` too).
- **`Spec.Sum` over `decimal`** adds with `+` in index order, so it matches a loop `total += term(k)` with its rounding (see [Totals](#totals-specsum)). When every term has a known size and scale such that no partial sum of fewer than 2^32 terms can need more than 96 bits (`long` or `int` terms converted to `decimal`), the sum is exact.
- A constant expression (`0.1 + 0.2 == 0.3`, `1e-20m * 1e-20m`) is the value the compiler computed.

---

## 4. Reading Elm-style compiler errors

When a rule breaks, Verifiable.NET formats compiler and query diagnostics in an Elm-inspired layout so you can spot the problem in seconds:

- A **banner** (`-- PROOF FAILED ---- File.cs`) naming the check and file
- A short, 78-column reflowed sentence saying what happened and where
- The **exact code** as you wrote it—single-line spans use `^` carets, while multi-line blocks switch to Elm-style `|>` gutter markers
- A **second linked snippet** (and IDE `AdditionalLocations`) whenever two locations matter—such as the failing `Spec.Ensures` / `[Invariant]` / callee `Spec.Requires` declaration (`VER102`), the first consumption or binding site of a `[MustConsume]` token (`VER007`), or an in-source unverified callee (`VER006`)
- **Why this rule exists** — showing your `because` / `description` string (or a context-specific rationale for Gatekeeper rules `VER001`–`VER007`)
- **Contract**, **Counterexample** (including the concrete `result` value), and **failed-clause pinpointing** showing which conjunct broke along with evaluated `Left` / `Right` values and boundary/off-by-one hints
- **Typo suggestions** (Damerau-Levenshtein `"Did you mean ...?"`) in `Verifiable.Query` and `[TypeAlias<T>]` generator checks (`VER202`)
- A concrete, context-specific **Fix:** line

When `VERIFIABLE_AGENT=1` is set in CI or AI agent environments, `VER102` appends one single-line `<verifiable-counterexample>{...}</verifiable-counterexample>` JSON payload containing `"reason"`, `"counterexample"`, `"smtHash"`, and `"fix"`.

For full ANSI-colored multi-line Elm output (without MSBuild's single-line console truncation) and Elm-style rewriting of standard C# (`CS*`) compiler errors, run `verifiable-query check --project MyProject.csproj`, `verifiable-query build MyProject.csproj`, or `verifiable-query check --sarif build.sarif` (`--color auto|always|never`, honoring `NO_COLOR`). Inside `[Verifiable]` methods, `VerifiableNullabilitySuppressor` also automatically suppresses redundant C# `CS8602`/`CS8604` nullable warnings whenever Z3 formally proves the expression is non-null (a string, a `Nullable<T>`, or a class or record). It hides a warning only when the analyzer's whole proof of the method holds: every obligation of the method is proved (so a loop invariant the non-null fact comes from must hold on entry and be preserved, and a callee whose guarantee it uses must have its precondition met), and the premises are not contradictory. Before #150 it checked only the non-null goal, so contradictory preconditions, an unproved loop invariant or a callee's unmet precondition hid the warning.

---

## 5. Validating HTTP and wire data cleanly (`[InboundPort]`)

**Problem:** Raw HTTP JSON uses primitives (`int`, `string`, `decimal`, mutable `List<T>`) and can violate your domain rules before reaching your core logic.

**Solution:** Decorate your entry-point method with `[InboundPort]`:

```csharp
[Verifiable]
public static class TodoEngine
{
    [InboundPort]
    public static TodoTransition Add(TodoBoard board, TodoTitle title, UnixTimestamp now) { /* ... */ }
}
```

`Verifiable.Generators` emits `RawTodoBoard`, `TodoBoardGate.TryMarshal(...)`, and `TodoEnginePort.Add(...)`, checking nested constrained fields, `[Invariant("...")]` checks, and leading `Spec.Requires(..., "...")` preconditions, returning `MarshalResult<T>` with human-readable `ContractViolation` objects you can serialize directly as `400 Bad Request`.

---

## 6. Tracking work that cannot be dropped (`[MustConsume]`)

**Problem:** Returning an unsaved command or uncommitted transaction token makes it easy for a refactor to accidentally skip committing or sending it on an error branch.

**Solution:** Mark the token struct `[MustConsume]`, create it normally, and consume it in `[ConsumesObligation]` methods (or return it up the call stack, or call `Obligation.Discard(token, "reason")`):

```csharp
[MustConsume]
public readonly record struct PendingTodoCommit(/* ... */);

[ConsumesObligation]
public static TodoCommitReceipt PersistCommit(SqliteConnection conn, PendingTodoCommit commit) { /* ... */ }
```

Every path that drops, overwrites, double-consumes, or discards a `[MustConsume]` value triggers `VER007 -- UNCONSUMED OBLIGATION` at compile time. The check follows `try`/`catch`/`finally` (a `finally` runs on every way out of the `try`, and a `catch` can start after any call in the `try`), loops, and a second consumption after only some branches consumed the token (`may be consumed more than once`).

To keep every token followable, `VER007` only accepts tokens in local variables and parameters:

- Pass a token only to a `[ConsumesObligation]` method (mark your own helper `[ConsumesObligation]` if it takes the token over). A call to any other method that takes the token by value is rejected.
- An `in` (or `ref readonly`) parameter *borrows* the token: the caller still owns it and must consume it afterwards, and the method may read it but must not consume, move or return it (`BORROWED OBLIGATION`). On a `[ConsumesObligation]` method, an `in` parameter is consumed like a by-value one. Lending a fresh token (`Peek(Create())`) drops it.
- Do not store a token in an array, tuple, `Nullable<T>`, collection, field or property (`VER007 -- UNTRACKED OBLIGATION`). Deconstruct a tuple straight into locals, or return it.
- The same goes for any type built from a token: a generic type with a token in its type arguments (`Result<Token, E>`, `Box<Token>`, `List<Token>`, `IEnumerable<Token>`), an array, a nested tuple or a `Task<Token>`. Such a value may be returned (which hands the token inside to the caller), awaited (`var t = await CreateAsync();`) or deconstructed, but not kept in a variable or parameter, passed to a method that is not `[ConsumesObligation]`, used as a receiver (`MakeResult().Value`) or dropped (`_ = MakeResult();`). A delegate type such as `Func<Token>` makes tokens rather than holding one, so it is not a wrapper.
- Do not convert a token to `object`, an interface or another type (`object o = token;`, passing it to an `object` or interface parameter, `Keep<object>(token)`): boxing makes a copy the analyzer cannot follow. Unboxing (`(Token)obj`) makes a fresh token, which must be consumed like any other.
- Do not hold a token in a field or property, either: a field or auto-property initializer (`static readonly T Shared = new(1);`) is rejected, and so is reading a token out of a field or property of another object (`Commit(holder.Tok)`), because each read would hand out the same obligation again. Pass the token itself. Reading a plain field of a token (`token.Id`) is fine. A property that returns a token is rejected even when only a field of it is read (`Fresh.Id`), because a property may make a new token on every read.
- A token made only to read it (`Create().Id`, `(c ? Create(1) : Create(2)).Id`, `(await CreateAsync()).Id`, `default(Token).Id`) is dropped on the spot. `default(Token)` and `new Token(...)` each make a fresh token, which must be consumed like any other; `VER007` does not limit where tokens may be made (that is a design choice for the token's author: a non-public constructor limits `new`, though not `default`).
- `using` on a token is a call to its `Dispose` on every way out of the scope. If `Dispose` is `[ConsumesObligation]`, the `using` consumes the token, so consuming it again inside the scope is a double consume. If `Dispose` is not a sink, the `using` does not consume it and the token must still be consumed.
- An async `[ConsumesObligation]` method must have its `Task` awaited or returned. `_ = CommitAsync(token)` is rejected. Passing it to `Task.WhenAll` counts only if the `WhenAll` task is itself awaited or returned (or to `Task.WaitAll`, which blocks); `Task.WhenAny` and `Task.WaitAny` wait for just one task, so they do not count.
- A token that a method hands back through an `out` parameter is tracked by the caller; a local function that consumes a captured token consumes it at each call, and one that consumes it and assigns a new token to the variable leaves the caller holding the new one. A recursive local function (directly or through other local functions) must not use a captured token, and a lambda or anonymous method must not capture one at all, even to read it: either may run any number of times (`Func<Token> clone = () => token;` hands out a copy on every call). Pass the token as an argument instead.
- A `catch` that carries on normally after an exception is a way out like any other: a token made inside the `try` that is still live where the exception could be thrown is reported, even though the `catch` cannot name it. (An exception that leaves the method is not checked.)

---

## 7. Choosing where verification applies (Scopes)

You rarely want to mark every individual helper method one by one. Scopes cascade downward cleanly:

1. **Assembly level** — `[assembly: Verifiable]` covers every type and method in your shared domain library (used by `TodoApp.Shared`).
2. **Type level** — `[Verifiable]` on a class or struct covers all its methods (used by `AccountingApp.Shared`).
3. **Method level** — `[Verifiable]` on one critical calculation inside a larger legacy service.
4. **Opt-out** — `[Unverifiable]` excludes a single shell/adapter method or helper inside an otherwise verified class or assembly.

Nearest attribute wins: a method `[Unverifiable]` overrides a class `[Verifiable]`, and a class `[Verifiable]` overrides `[assembly: VerifiableCandidate]`.

**Compiler-written members.** Only members the compiler writes itself are left out: a record's own `Equals`, `GetHashCode`, `ToString`, `PrintMembers`, `Deconstruct`, `==`/`!=` and copy constructor. A method you write is checked whatever its name, so a hand-written `Equals`, `ToString` or `Deconstruct` on a `[Verifiable]` record must pass the gatekeeper and prove its contracts like any other (before #146 such methods were skipped by name, while callers relied on their unproved `Spec.Ensures`). Top-level statements are checked too, under `[assembly: Verifiable]`.

**Generated code.** A file named `*.g.cs` or headed `// <auto-generated/>` is checked like any other: looking generated does not take code out of verification. Only two things are left out. The Verifiable generators' own output (the files Roslyn puts under `Verifiable.Generators/Verifiable.Generators.<Generator>/`, such as `*.Refined.g.cs` or `*.ValueTable.g.cs`, that start with the generators' marker line, which holds a hash of the file's text) is not analysed; callers rely on its contracts. A hand-written file at such a path, or generated code copied there and edited, has no matching marker and is analysed (before #146 the path alone was enough). A `[GeneratedRegex]` member's generated body is modelled as the regex. Also, `[assembly: Verifiable]` does not cover code a tool marked `[GeneratedCode]` (the Regex and System.Text.Json generators' output, a test SDK's entry point): that code stays unverified, so verified code cannot call it (`VER006`). Put `[Verifiable]` on such a type to verify it.

---

## 8. Migrating legacy C# safely (`[VerifiableCandidate]` + CodeFixes)

**Problem:** Flipping `[Verifiable]` onto an older service immediately raises too many errors at once.

**Solution:**

1. Start with `[VerifiableCandidate]` at the assembly or class level. Every `VER001`–`VER006` rule reports as a **warning** instead of an error.
2. Apply automated refactorings from `Verifiable.CodeFixes`:
   - `VER001` / `VER002`: Freeze mutable classes/collections into `readonly record struct` and `Immutable*` collections.
   - `VER004`: The code fix hoists an eager clock or GUID read in a private method only when all callers can be updated safely in the same document. For public APIs, optional parameters, or reads inside a loop or lambda, move the operation to the calling shell manually. Supply one value per item when the original operation ran once per item.
   - `VER005`: Convert `throw` statements into explicit `Result<T, TError>` returns.
   - `VER006`: Apply **Sandwich I/O splitting** to separate I/O at the edges from pure logic in the middle.
3. Promote `[VerifiableCandidate]` to `[Verifiable]`, add `[TypeAlias<T>("...")]` types and `Spec.*` contracts, and let Z3 verify your core logic.

---

## 9. Asking Formal Questions (`Verifiable.Query` / `verifiable-query`)

**Problem:** You want to verify a domain hypothesis right now (for example *"does every ledger transition preserve `TotalDebits == TotalCredits`?"*), check why a property holds, or test a `--assume` hypothesis without modifying your source files.

**Solution:** Use `Verifiable.Query` (`verifiable-query`, a .NET command-line tool that needs only .NET and Z3; see [Install](#install)):

- **Check a single method (`ask`):**
  ```bash
  dotnet run --project src/Verifiable.Query -c Release -- ask \
    --project samples/AccountingApp/AccountingApp.Shared/AccountingApp.Shared.csproj \
    --target LedgerEngine.PostTransfer \
    --assume "result.IsSuccess" \
    --assert "result.State.TotalDebits >= state.TotalDebits"
  ```
- **Verify an invariant across every method returning a type (`check-invariant`):**
  ```bash
  dotnet run --project src/Verifiable.Query -c Release -- check-invariant \
    --project samples/AccountingApp/AccountingApp.Shared/AccountingApp.Shared.csproj \
    --type LedgerState \
    --expr "s => s.TotalDebits == s.TotalCredits"
  ```
- **Inspect available types, `[Invariant]` members, and `[Verifiable]` methods (`list`):**
  ```bash
  dotnet run --project src/Verifiable.Query -c Release -- list \
    --project samples/AccountingApp/AccountingApp.Shared/AccountingApp.Shared.csproj
  ```
- **Query quick snippets from stdin (`--stdin`) or standalone `.cs` files (`--file`):**
  Pipe C# directly into `--stdin`, or pass `--file FileA.cs --file FileB.cs`.

Before it checks the claim, `ask` proves the safety obligations on the way (overflow, division by zero, collection bounds, callee preconditions). If Z3 finds inputs that break one of them, the answer is `refuted` (exit `1`): the method fails before it returns for those inputs, and the message names the obligation and gives the inputs. If Z3 cannot decide one, the answer is `undecided` (exit `2`). Either way, bound the inputs with `Spec.Requires` or `--assume` and ask again.

### Exit codes and machine output

Every command uses the same exit codes, and JSON `status` gives the same word:

| Exit | `status` | Meaning |
| --- | --- | --- |
| `0` | `proved` | The claim was proved on every reachable path (the Z3 unsat core lists the `[Invariant]`, `[TypeAlias<T>]` and `Spec.Requires` rules used, with their `because` text; a proof whose premises are unreachable is flagged as vacuous), or the check or report found nothing wrong. |
| `1` | `refuted` | A counterexample was found (with `file:line`), or `check` / `build` found proof or rule errors, or a report found what it looks for (an uncovered clause, a hole, a changed lock entry, an open contract, a failing row, a broken proof). |
| `2` | `undecided` | The solver timed out or answered `unknown` (`VER103`, `VER106`), or a safety obligation of `ask` could not be proved, and nothing was refuted. |
| `3` | `input_error` | Bad arguments, a missing file, code that does not compile (`CS*`), a malformed clause manifest (`VER404`), or a query expression that does not bind (the message lists the names in scope). |
| `4` | `tool_missing` | Z3 was not found (`VER104`). Run `verifiable-query tools install z3`, set `VERIFIABLE_Z3_PATH`, or pass `--z3 <path>`. |

Pass `--format json` for one JSON document on standard output. Its first property is `schema` (for example `verifiable-query/check@1`), and each command's schema is published in [`docs/schemas`](schemas/). With the default `--format elm` and `VERIFIABLE_AGENT=1`, the same JSON is appended on one line inside `<verifiable-query-result>`, `<verifiable-check-result>` or `<verifiable-symbols>` tags. The full output contract (paging, byte-identical output, field lists) is in [`docs/agents.md`, section 4](agents.md#4-verifiablequery-cli-agent-schema).

### Command reference

`verifiable-query --help` prints the usage, and `verifiable-query describe --format json` lists every command with its options and schema. Commands that read sources take `--project <csproj-or-dir>`, `--file <a.cs>` (repeatable) or `--stdin`; `build`, `clauses`, `holes`, `lock`, `one-answer`, `export` and `attest` also take the project as their first argument. Every command takes `--format json|elm`; `ask`, `check-invariant`, `check`, `one-answer`, `impact` and `tools` take `--z3 <path>`.

| Command | What it does | Main options | Exit codes | Schema |
| --- | --- | --- | --- | --- |
| `ask` | Prove or refute a boolean claim about a method's result (`result` is the return value). | `--target Type.Method` or `Type`, `--all`, `--assert` (alias `--expr`), `--assume`, `--because`, `--timeout <ms>` (default 5000), `--verbose` | 0–4 | `query@1` |
| `check-invariant` | Check a claim on every `[Verifiable]` method that returns a given type. | `--type`, `--expr` (alias `--assert`), `--assume`, `--because`, `--timeout` | 0–4 | `query@1` |
| `check` | Compile, run every analyzer and prove with Z3, in process, and print each diagnostic in full. With `--sarif <file>` it presents a SARIF 2.1 log from `dotnet build -p:ErrorLog=build.sarif%2Cversion=2.1` instead. | `--target`/`--symbol` (only these symbols), `--clause <ids>` (only the symbols that carry them), `--timeout <ms>` (default 2500), `--stats`, `--no-warnings`, `--color auto\|always\|never`, `--limit`, `--cursor` | 0–4 | `check@1` |
| `build` | Run `dotnet build` on a project or solution and present its `CS*` and `VER*` diagnostics. Arguments after `--` go to `dotnet build`. | `--no-warnings`, `--color`, `--limit`, `--cursor` | 0–4 | `check@1` |
| `list` | List queryable `[Verifiable]` methods, `[Invariant]` members and constrained types. | `--limit`, `--cursor` | 0, 3 | `list@1` |
| `clauses` | Map clause IDs to the contracts, types and `[Clause]` records that carry them ([section 12](#12-clause-ids-and-coverage-clause-verifiableclausesjson)). | `--manifest`, `--out` | 0, 1, 3 | `clauses@1` |
| `holes` | List every `Spec.Hole` ([Holes](#holes-bodies-not-written-yet)). | `--manifest`, `--out` | 0, 1 (any hole), 3 | `holes@1` |
| `lock` | Write `verifiable.lock.json`, or with `--check` report what changed ([Contract lock](#contract-lock)). | `--out`, `--symbols <pattern>`, `--check` | 0, 1, 3 | `lock@1` |
| `one-answer` | Report whether each contract fixes one result ([section 14](#14-one-answer-check-anyvalidresult-verifiablerequireoneanswer)). | `--out`, `--symbol <pattern>`, `--timeout` | 0, 1, 3 | `one-answer@1` |
| `export` | Print every contract as JSON expression trees ([section 13](#13-contract-export-verifiable-query-export)). | `--out`, `--limit`, `--offset`, `--cursor` | 0, 3 | `export@1` |
| `attest` | Verify a project or solution with every check forced on, whatever its build settings say, and write a deterministic attestation of what was verified with what ([Attestation](#attestation-verifiable-query-attest)). | `--out`, `--z3`, `--rlimit` | 0, 1 (any finding), 2 (only undecided), 3, 4 | `attest@1` |
| `impact` | Compare an export from before a change with one from after (`--new`) or with the new sources (`--project`), and list the proofs each change breaks. | `--old <export.json>`, `--new <export.json>` | 0, 1 (a proof broke), 3 | `impact@1` |
| `pack` | Everything an agent needs to work on one method: signature, contracts, clause text, types, helpers, callers. | `--target` or `--clause`, `--max-tokens <n>`, `--manifest`, `--limit`, `--cursor` | 0, 3 | `pack@1` |
| `fix` | Run the IDE code fixes and return them as text edits; `--apply` writes them. | `--rule <id>`, `--target`, `--apply`, `--limit`, `--cursor` | 0, 3 | `fix@1` |
| `data` | Run the real `IsValid` and `[Invariant]` code over existing rows and count failures by rule and clause. | `--type`, `--rows <file.csv\|file.json>`, or `--sql <query> --connection <cs>` (SQLite) | 0, 1 (a row fails), 3 | `data@1` |
| `explain` | Explain rules: why each exists, how to fix it, a worked example, and its code fixes. Without IDs it lists every rule. | rule IDs, e.g. `explain VER102 VER105` | 0, 3 (unknown ID) | `explain@1` |
| `describe` | List every command, its options, its schema and the exit codes. | | 0 | `describe@1` |
| `tools` | `tools status [z3]` shows the pinned native tools; `tools install [z3]` downloads and checks the pinned Z3. | `--to <dir>`, `--force` | 0, 3, 4 (status: a tool is missing) | `tools@1` |
| `mcp` | Serve every command except `build` (and `mcp` itself) as a Model Context Protocol tool over stdio. Each call gives the same JSON as `--format json`. | | | (JSON-RPC) |

How agents use `pack`, `check --target`, `fix`, `explain`, `data`, `impact`, `mcp` and `tools` in a fill loop is described in [`docs/agents.md`](agents.md#4-verifiablequery-cli-agent-schema), with each command's options and output in detail.

---

## 10. Diagnostic Reference (`VER001`–`VER411`)

Every Verifiable diagnostic is listed here with its default severity (an error unless the row says otherwise). `verifiable-query explain <ID>` gives the same rule with a worked example. The second column is the banner title of the Elm-style message. `VER112`–`VER114`, `VER204`–`VER209` and `VER401`–`VER408` have plain one-paragraph messages (`VER408` starts with `HOLE:`); for them the column is a short name.

| Code | Title | What Happened & Typical Fix |
| --- | --- | --- |
| `VER001` | `MUTABLE STATE` | Mutable class, non-readonly struct, settable property, or `ref`/`out` aliasing inside a verified cage (a `ref` or `ref readonly` local, a `ref`/`out` parameter). Also a `ref` return (method or property), unsafe code (`unsafe` members and blocks, pointers, `&x`, function pointers `delegate*`) and a field-like `event` (a hidden mutable delegate field). Use `readonly record struct` or immutable `record` with `with`. |
| `VER002` | `MUTABLE COLLECTION` | Mutable collection (`List<T>`, `Dictionary<K,V>`, `T[]`, `HashSet<T>`, the interfaces with mutators `IList<T>`, `ICollection<T>`, `IDictionary<K,V>`, `ISet<T>`, the `System.Collections.Concurrent` collections, `Span<T>`, `Memory<T>`, `StringBuilder`). `IReadOnlyList<T>` and `ReadOnlySpan<T>` pass this check, but the prover does not read an `IReadOnlyList<T>` it only knows through the interface (VER101). Switch to `ImmutableList<T>`, `ImmutableDictionary<K,V>`, `ImmutableHashSet<T>`, or `ImmutableArray<T>`. |
| `VER003` | `UNCHECKED INITIALIZATION` | `default(T)` or `new T()` skipped `[TypeAlias<T>]` / `[Invariant]`. Construct via `T.From(...)`, `T.TryFrom(...)`, or `[InboundPort]`. |
| `VER004` | `AMBIENT AUTHORITY` | Called `DateTime.Now`/`UtcNow`, `Guid.NewGuid()`, `Random`, `Stopwatch`, `Environment.*`, or touched mutable static state. Also a value of a type that holds state shared between threads or set up on first use: `Lazy<T>`, `ThreadLocal<T>`, `AsyncLocal<T>` and the other `System.Threading` and `System.Threading.Channels` types. Pass values in as parameters. |
| `VER005` | `DISALLOWED CONTROL FLOW` | A `while`, `do` or `foreach` loop with no `Spec.LoopInvariant` or `Spec.Decreases`, an `async` or `Task`-returning method, `await`, `throw`, `try`/`catch`, `lock`, `goto`, or a local function (its body is not analysed: use a `static` method instead). Annotate loops with `Spec.LoopInvariant` + `Spec.Decreases`; use `Result<T, TError>` instead of exceptions. |
| `VER006` | `UNVERIFIED CALL` | Called an unverified external method, reflection, `dynamic`, or a delegate, or a member of another assembly whose preconditions that assembly could not export (see Cross-assembly verification in section 3; the message gives the reason). Also a member of code a tool marked `[GeneratedCode]` that is not itself `[Verifiable]` (see section 7). A user-defined operator or conversion (`+`, `==`, `implicit`/`explicit operator`) is a call too: it is refused unless its type is `[Verifiable]` (here or in its own assembly), the compiler wrote it (a record's `==`), or it is the framework's (`decimal`, `DateTime`, ...). Before #146 every conversion, and every operator from another assembly, was trusted. String concatenation with a value that is not a string (`"#" + x`, `s += x`) calls `x.ToString()`, and that call is checked as if written out: a `char` or a `[Verifiable]` type's `ToString` is fine, but an unverified one, `object`'s virtual one, or a number's (formatted with the current culture) is refused (before #146 it was not checked). Reading a static field or property of a type that is not `[Verifiable]` runs its static constructor and static initializers first: the read is refused when that code does more than compute a value from constants and verified calls (it calls unverified code, reads the clock, throws, ...). Also an `extern` method (a `[DllImport]` P/Invoke, an `InternalCall`) declared in verified scope, and every call to one: it runs native code there is nothing to prove about (`[PureAxiom]` trusts it on purpose). Delegate types (`Func<>`, `Action<>`, any `delegate`) are also refused as a parameter, field, property, return type or local: a delegate holds code the prover cannot see. Pass data, call a `[Verifiable]` method directly, or `switch` over an enum. Mark deterministic helpers `[Verifiable]` / `[PureAxiom]`, or move I/O to the outer shell. |
| `VER007` | `UNCONSUMED OBLIGATION` / `UNTRACKED OBLIGATION` | Dropped, overwrote, discarded, or double-consumed a `[MustConsume]` token, passed it to a method that is not `[ConsumesObligation]`, or stored it in an array, tuple, `Nullable<T>`, field or collection. Route it to `[ConsumesObligation]`, return it, or call `Obligation.Discard(...)`. |
| `VER101` | `UNSUPPORTED CONTRACT` / `METHOD NOT CHECKED` | Contract or code could not be lowered to SMT (for example mismatched `Spec.Ensures<T>` return type, `Spec.LoopInvariant` placed outside a loop or below another loop-body statement, a `while`/`do`/`for` loop with no `Spec.Decreases`, or a recursive method with no `Spec.Decreases`). Rewrite with supported pure expressions. In a `[Verifiable]` method with no contracts and no obligation found, it is a warning, so the method does not look proved; mark it `[Unverifiable]` if it needs no proof. A loop or recursive call with no `Spec.Decreases` (and a switch expression that may miss a case) is an error even there: callers are proved as if the call returns (before #146 a contract-free `for (;;)` was only a warning). A `Spec.Requires` / `Spec.RequiresWhen` that is not in the method's leading contract block (inside a branch, loop, lambda or local function, or after an ordinary statement) is also `VER101`: it is not a precondition, so move it to the top of the method, or use `Spec.RequiresWhen(condition, requirement, because)` or an `if` guard in callers. |
| `VER102` | `PROOF FAILED` | Z3 proved a contract can be violated and produced a counterexample plus your `because`/`description` spirit text. Strengthen `Spec.Requires` or fix the bug. |
| `VER103` | `SOLVER COULD NOT DECIDE` | Z3 returned `unknown` or timed out. Simplify non-linear arithmetic, add loop invariants, or split helper lemmas. |
| `VER104` | `Z3 SOLVER NOT FOUND` | Z3 binary missing (`scripts/install-z3.ps1` / `scripts/install-z3.sh`), so no proof was checked. Build error by default, because unchecked code must not pass as verified. To build without proofs on purpose, set `<VerifiableAllowMissingZ3>true</VerifiableAllowMissingZ3>` (downgrades it to a warning). |
| `VER105` | `CONTRADICTORY PREMISES` | A proof rests on assumptions that cannot hold, so Z3 would "prove" any contract there. Reported at the method when no input satisfies all its assumptions (`Spec.Requires`, `[Invariant]`, `[TypeAlias<T>]`, callee guarantees, ...), listing the ones that clash with their clause IDs (`clause:` on a `Spec` call, `Clause =` on an attribute). This includes a method with nothing else to prove (only `Spec.Requires`, a `void` method) and one whose body is a `Spec.Hole`: preconditions that the rules of the parameter types rule out mean the method can never be called. Also reported at a type when no value satisfies all its own rules (`IsValid` of a `[TypeAlias<T>]` / `[Refined<T>]` type, its `[Invariant]` members, and the rules of its fields' types), even if no method uses it; a method that takes such a type is then not reported again when the type is `[Verifiable]` (every `[TypeAlias<T>]` type is). Likewise a type that holds a field whose type admits no value is not reported again only when that field type is `[Verifiable]`; otherwise it reports too, since a report at an unverified type could be suppressed unseen (#146). Also reported at a call when the callee's `Spec.Ensures` (or `[PureAxiom]`) cannot hold there, although the call is reachable: every goal after it on that path would be vacuous. The guarantee is checked against everything assumed on its path, including facts the prover states later in the method (a decimal compared later, for example), and it is checked even when the whole-method check is undecided (`VER106`) (#205). Fix the conflicting rule. Dead branches and unreachable calls are not reported. Only the `Spec.Requires` calls in the leading contract block are entry preconditions; one inside a branch is a `VER101` error and is not assumed. |
| `VER106` | `VACUITY CHECK UNDECIDED` | Warning. Z3 could not decide, within its fixed work budget, whether a method's assumptions, or a callee guarantee at one of its calls, can hold, so its proofs may be vacuous. Reported once per method, or at a type when Z3 cannot decide whether any value satisfies its rules. Simplify the contracts it relies on (non-linear arithmetic, quantifiers) or split it into helpers with their own contracts. |
| `VER107` | `PROOF CHECK WEAKENED` | A setting lowers a proof check (`VER101`-`VER106`) or any other Verifiable error below an error, so unproved code would build. "Any other Verifiable error" means every ID whose descriptor's default severity is `Error` (the gatekeeper's `VER001`-`VER007`, migrations, clause and lock errors, holes `VER408`, `VER410`, the generator and effects errors `VER201`-`VER209`); the list is read from the descriptors, so a new error ID is covered. Warnings by design (`VER101`'s warning form, `VER211`, `VER403`, `VER411`) and suggestions (`VER212`, `VER301`, `VER302`) stay yours to tune. The settings: `<NoWarn>` / `-nowarn`, a ruleset, `dotnet_diagnostic.<ID>.severity` (or a category or all-analyzer severity) in `.editorconfig` / `.globalconfig`, `#pragma warning disable`, or `[SuppressMessage]` / `[assembly: SuppressMessage]`; and a non-empty `<VerifiableScope>` build property, which proves only the methods it names (the scope of `verifiable-query check --target` / `--clause` is passed to the prover directly and is not reported). Reported once per setting, at the pragma or attribute, or without a location for project-wide settings. The message names the setting and how to undo it. Only checked in projects (and, for file-level settings, files) with `[Verifiable]` code. Default severity: `Error`; with `<VerifiableAllowWeakenedProofs>true</VerifiableAllowWeakenedProofs>` it is a `Warning`, so a project that weakens a check on purpose still lists every weakening. `VER104` as a warning under `VerifiableAllowMissingZ3` is the deliberate opt-out and is not reported. Limits: `VER107` itself can be switched off the same ways, and `<WarningsNotAsErrors>` only changes promotion, so it is not reported (see `docs/trusted-core.md`). |
| `VER112` | `MIGRATION CANNOT BE PROVED TOTAL` | A `[Migration]` must be static, in `[Verifiable]` code, return the new type itself (not nullable, not `Result`), and assume nothing but the old types' rules: a `Spec.Requires` / `Spec.RequiresWhen` or `[NonDefault]` parameter on a migration is refused, because old values outside it would have no proved mapping. See `docs/agents.md`, Proved migrations. |
| `VER113` | `MIGRATION DROPS A FIELD WITHOUT NAMING IT` | A stored field of an old type is neither read nor listed in `Drops`. Reads inside contracts or `nameof` do not count; passing the whole old value to a helper counts only the fields that helper (a non-virtual method with a body in the same project) reads; any other use of the whole value counts as reading none. |
| `VER114` | `MIGRATION DROPS LIST IS WRONG` | A `Drops` entry names a field that does not exist, or that the mapping reads. |
| `VER201` | `INVALID CONSTRAINED TYPE` | Type with `[TypeAlias<T>]` / `[Refined<T>]` is missing `readonly partial record struct` modifiers. |
| `VER202` | `MISSING ISVALID PREDICATE` | Constrained struct is missing `public static bool IsValid(T value) => ...;`. |
| `VER203` | `INVALID MAPTO PROJECTION` | `[MapTo]` declaration is malformed, missing a matching source member for a target field/parameter, or requires narrowing/validation (use `[InboundPort]` for `[TypeAlias<T>]` targets). |
| `VER204` | `VALUE TABLE GAP` | A `[ValueTable]` leaves a day between two rows with no value: a row's `To` is more than one day before the next row's start. The message names the dates and points at the row. Make each `To` the day before the next start, or leave `To` out. See `docs/agents.md`, Dated rules and value tables. |
| `VER205` | `VALUE TABLE OVERLAP` | Two `[ValueTable]` rows cover the same day: a row's `To` is on or after the next row's start, or two rows start on the same date. Shorten one range. |
| `VER206` | `INVALID VALUE TABLE` | A `[ValueTable]` cannot be read: it is not on a non-nested `static partial class`, a date is not `yyyy-MM-dd`, a `To` is before its start, the rows give different value types, a value does not fit the type, or the type is not `int`, `long`, `decimal`, `double`, `bool` or `string` (use `[ValueTable<decimal>]` for `decimal`). |
| `VER207` | `INVALID DATED RULE` | The `[EffectiveFrom]` versions of a rule cannot be dispatched: no `Rule = "Name"`, not in a `static partial class`, a date that is not `yyyy-MM-dd`, two versions on the same date, versions with different signatures, generic versions or `ref` / `in` / `out` parameters, or a version contract that reads a local variable (the dispatcher could not repeat it). |
| `VER208` | `INVALID EFFECTS DECLARATION` | An `[Effects]` interface is not a non-nested partial interface, or an effect is not a `void`, non-generic instance method without `ref`/`out`, with a distinct name and no body. A default body would let shells that do not handle the effect compile. See `docs/agents.md`, Effects for the outer shell. |
| `VER209` | `TYPE DERIVES FROM A CLOSED EFFECTS UNION` | A type in the project derives from a generated effects union (it would have to override `OnlyTheGeneratedCasesMayDeriveFromThisUnion`, otherwise it is `CS0534`). The shell's `Handle` would not know it, and the union's copy constructor throws for it. Add an effect to the `[Effects]` interface instead. |
| `VER211` | `PRECONDITION NOT EXPORTED`, `TYPE RULE NOT EXPORTED`, `PROPERTY NOT EXPORTED` | A precondition of a member other assemblies can call (a method, constructor or property accessor), a type rule (`IsValid`, `[Invariant]`) of a type they can construct, or a computed property's value cannot be written into the contract metadata (it uses a private helper, an unwritable private constant or another generator's member, or the member is an accessor or has `ref`/`in`/`out` parameters). Warning: the calls, constructions or reads from other assemblies that need it are refused with `VER006` either way. Make the helper public (or internal with `[InternalsVisibleTo]`), or inline the condition. |
| `VER212` | `POSTCONDITION NOT EXPORTED`, `TYPE RULE NOT EXPORTED` | A postcondition, or a rule of a type other assemblies cannot construct, cannot be exported, for the same reasons. Info: callers in other assemblies cannot rely on it, and nothing else changes. |
| `VER301` | `COMPLEX CONTRACT` | `Spec.Requires` / `Spec.Ensures` packs more than 3 top-level `&&` clauses (configurable via `verifiable.max_spec_clauses` / `VerifiableMaxSpecClauses`, with an automatic split CodeFix) or uses nested ternaries. Default severity: `Info` (configurable via `.editorconfig`). |
| `VER302` | `MISSING CONTRACT EXPLANATION` | A `[Verifiable]` `Spec.Requires` / `Spec.Ensures` call omits or leaves blank its plain-English `because` string. Default severity: `Info` (configurable via `.editorconfig`). |
| `VER401` | `UNKNOWN CLAUSE` | A contract or constrained type names a clause ID that is not in `verifiable.clauses.json`. Only checked when the project has a manifest. Default severity: `Error`. |
| `VER402` | `UNCOVERED CLAUSE` | A clause in the manifest has no contract, type alias, refinement, invariant or `[Clause]` in this project that names it. Reported at the clause's entry in the manifest. Default severity: `Error`. |
| `VER403` | `MISSING CLAUSE ID` | With a manifest present, a `Requires`/`Ensures` or constrained type in `[Verifiable]` scope has no clause ID. One warning per construct. `Spec.LoopInvariant`, `Spec.Decreases` and contracts marked `clause: Spec.Technical` are not reported. |
| `VER404` | `INVALID CLAUSE` | A `clause` is not a constant string, or is empty or contains whitespace; `Spec.Hole(Spec.Technical)` or `[Clause(Spec.Technical)]` (`Spec.Technical` is reserved for technical contracts); or the manifest itself is malformed (bad JSON, empty, whitespace or duplicate ID). Reported even without a manifest. Default severity: `Error`. |
| `VER405` | `LOCKED CONTRACT CHANGED` | A member listed in `verifiable.lock.json` has a contract whose hash differs from the lock: its leading `Spec.*` block, parameters, return type or constraint attributes, an attribute that changes whether or how it is checked (`[PureAxiom]`, `[Unverifiable]`, `[AnyValidResult]`, `[GeneratedCode]`, arithmetic and scope attributes), or a helper body, constant, enum or type rule the contract reaches. The message names the member and clause and shows both hashes. Reported at the contract block. Default severity: `Error`. |
| `VER406` | `LOCKED MEMBER MISSING` | A lock entry names a member that no longer exists in the project (renamed, moved or deleted). Reported at the entry in the lock file. Default severity: `Error`. |
| `VER407` | `INVALID CONTRACT LOCK` | `verifiable.lock.json` is malformed: bad JSON, wrong or missing `version`, duplicate symbol, or a hash that is not `sha256:` plus 64 lowercase hex digits; or the project has more than one file of that name (reported at each, and none is used). A format 1 or 2 lock (written before hashes covered what format 3 covers: helpers, constants, checking attributes, the rules of the types a contract uses) is reported once with a request to rewrite it with `verifiable-query lock`. Default severity: `Error`. |
| `VER408` | `HOLE` | A `Spec.Hole` marks a body that is not written yet. One error per hole, at the call, naming the method and the clause (with its manifest text if there is one). Always an error, in Debug and Release. The method is never proved. See section 12, Holes. |
| `VER410` | `CONTRACT ALLOWS MORE THAN ONE RESULT` | Only with `<VerifiableRequireOneAnswer>true</VerifiableRequireOneAnswer>`. For a `[Verifiable]` method with a `Spec.Ensures`, Z3 found an input where two different results both meet the contract, so a body that passes the proof may not be the one intended. The message gives the input and the two results. Mark the method `[AnyValidResult("why")]` if several answers are really acceptable. Default severity: `Error`. See section 14. |
| `VER411` | `COULD NOT TELL IF THE CONTRACT FIXES ONE RESULT` | Only with `VerifiableRequireOneAnswer`. Z3 could not decide, the result type cannot be compared, or the result holds a collection so the difference found may not be real. Default severity: `Warning`. |

---

## 11. Worked Samples

See [**`samples/README.md`**](../samples/README.md) for full walkthroughs, GalaxyCheck property suites, SQLite crash/replay tests, `verifiable-query` proof outputs, and real bug counterexamples across:

- [**TodoApp**](../samples/TodoApp/README.md) — workflow state machine, `[MustConsume]` UI/API/SQLite protocol, and `CountItemsByStatus` loop proof.
- [**AccountingApp**](../samples/AccountingApp/README.md) — double-entry ledger, 3-leg fee splits, `ComputeTrialBalance`, and entry reversals.
- [**InventoryPricing**](../samples/InventoryPricing/README.md) — overflow/underflow proofs (the default; `[CheckedArithmetic]` for BitVec), `BasisPoints` share bounds, and `WarehouseBin.ReadUnchecked`.

## 12. Clause IDs and coverage (`clause:`, `verifiable.clauses.json`)

If a person signs off spec sentences ("clauses") and code is generated or written from them, the build can check that nothing was dropped and nothing was invented. Give each sentence an ID (`C1`, `C2`, ...) and tag the code that came from it.

**Tag a contract** with the optional last argument `clause` (a constant string, so a literal or a `const` field; named or positional):

```csharp
Spec.Ensures<bool>(r => r, "A booking ends after it starts", clause: "C2");
```

All of `Requires`, `RequiresWhen`, `Ensures`, `EnsuresWhen`, `LoopInvariant` and `Decreases` take it. **Tag a type or invariant** with the `Clause` property:

```csharp
[TypeAlias<decimal>("Prices are never negative", Clause = "C1")]
```

`[Refined<T>]`, `[Invariant]`, `[ValueTable]`, `[EffectiveFrom]` and `[Migration]` take `Clause` too. A clause ID never changes a proof; it is only read by the traceability checks below.

**Technical contracts (`clause: Spec.Technical`).** Some contracts exist for the proof, not for a spec sentence (a range guard that keeps arithmetic from overflowing, a helper precondition). Mark one with the constant `Spec.Technical` (`Spec.Requires(x < 1000, "Keeps the sum in range.", clause: Spec.Technical)`, or `Clause = Spec.Technical` on an attribute) so it stays out of the `VER403` gate. It is proved and checked exactly like any other contract. `Spec.Technical` is never a clause ID: it is not matched against the manifest (no `VER401`) and never covers a clause. `Spec.LoopInvariant` and `Spec.Decreases` never need a clause at all: they are proof structure and `VER403` skips them (a clause on them is still allowed and still counts). `Spec.Hole(Spec.Technical)` is a `VER404` error, because a hole is spec work still to do and so has to point at a real clause (or none).

**Tag a record's fields (`[Clause]`).** A definition clause such as "Every loan has a book and a member" maps to a record's fields, not to a contract, and would otherwise stay uncovered (`VER402`). Put `[Clause("L1")]` on the type, a property, a field or a record's primary-constructor parameter (it may be repeated):

```csharp
[Clause("L1")]
public sealed record Loan(BookId Book, MemberId Member);
```

It counts as coverage for the clause, an ID that is not in the manifest is a `VER401`, it appears in the `clauses` report with kind `definition`, in the export as kind `definition`, and it is part of the contract lock (changing or removing it is a `VER405`). It never changes a proof. `[Clause(Spec.Technical)]` is a `VER404` error: there is nothing technical about a field link, so the attribute would mean nothing.

**The manifest** is an `AdditionalFiles` item named `verifiable.clauses.json` (any folder; the name is matched ignoring case):

```xml
<ItemGroup><AdditionalFiles Include="verifiable.clauses.json" /></ItemGroup>
```
```json
{ "clauses": [ { "id": "C1", "text": "Prices are never negative." } ] }
```

IDs must not be empty, must not contain whitespace, and must be unique; they are compared exactly (case-sensitive). `text` is optional. With a manifest the build reports `VER401` (unknown clause), `VER402` (clause with no construct) and `VER403` (contract, type alias, refinement or invariant in `[Verifiable]` scope with no clause; loop invariants, termination measures and `clause: Spec.Technical` contracts are not counted). Without a manifest only `VER404` (an unusable ID) can appear, so existing projects see no change. A malformed manifest is a `VER404` error at the file.

The NuGet package adds `verifiable.clauses.json` (and `verifiable.lock.json`) from the project folder to `AdditionalFiles` on its own, unless the project already lists a file of that name, so the `<AdditionalFiles>` line above is optional.

**Only proved contracts count.** A contract counts as coverage only if the build proves it: it must be in `[Verifiable]` scope, not on an `[Unverifiable]` or `[VerifiableCandidate]` member and not in unmarked code. A clause named only by an unproved contract is `VER402`. `[TypeAlias]` and `[Refined]` types always count (their generator makes them `[Verifiable]`), and so does `[Clause]` (a link to a spec sentence, with nothing to prove); `[Invariant]` follows the scope of the type it sits on.

**Limits.** `VER402` counts constructs in the current project only. A clause covered in another project must be listed only in that project's manifest. The Verifiable generators' own output is not counted; hand-written `*.g.cs` and `<auto-generated>` files are counted like any other. `[ValueTable]`, `[ValueTable<T>]`, `[EffectiveFrom]` and `[Migration]` take a `Clause` property that is read like the one on `[TypeAlias]`: an ID that is not in the manifest is `VER401`, an empty or whitespace ID is `VER404`, `Clause = Spec.Technical` leaves it out of the gate, and it appears in the `clauses` report (kinds `valueTable`, `effectiveFrom`, `migration`). A table row counts as coverage (the generator proves the table has no gap or overlap); an `[EffectiveFrom]` version or a `[Migration]` counts only when its method is in `[Verifiable]` scope, so is proved. They never raise `VER403` when they carry no clause.

**The JSON report.** Analyzers cannot write files, so the report comes from the query tool:

```
verifiable-query clauses <project-or-dir> [--manifest verifiable.clauses.json] [--out clauses.json]
```

It prints `{ "clauses": [ { "id", "text", "constructs": [ { "kind", "symbol", "because", "file", "line" } ] } ], "unknownClauses", "uncoveredClauses", "unfilledClauses", "constructsWithoutClause", "technical" (same shape as a construct: the `Spec.Technical` contracts), "unchecked" (same shape: contracts that name a clause but are never proved, so they do not count as coverage), "invalidClauses" }`, sorted by ID, then symbol, then line. Without `--manifest` it uses `verifiable.clauses.json` in the project folder if there is one. Exit code `0` when every clause is covered and none is unknown or invalid, `1` otherwise, `3` for a load error or malformed manifest.

### Contract lock

Contracts sit at the top of the method body, so whoever fills in the body edits the same method that holds the spec. The contract lock stops them weakening a contract until the proof passes. The spec pipeline (the generator) records a hash of each generated member's contract in `verifiable.lock.json`; the build fails if any locked contract later changes.

```json
{
  "version": 3,
  "locked": [
    { "symbol": "M:Bookings.Schedule.Book(Bookings.Schedule,Bookings.Booking)", "hash": "sha256:9f2c...", "clause": "C3" }
  ]
}
```

`version` is `3`. `symbol` is the member's documentation comment ID. `hash` is `sha256:` and 64 lowercase hex digits. `clause` is optional and only used in messages. Keep the entries sorted by symbol. The file is an `AdditionalFiles` item matched by name (the NuGet package adds it from the project folder automatically). Without a lock file nothing is checked. A project has one lock: if two or more `AdditionalFiles` have that name, each is a `VER407` and none is used, so a second (for example empty) lock cannot stand in for the real one. Merge them into one file.

**What is hashed.** The syntax is stripped of comments and whitespace and re-spaced, so reformatting or editing comments never breaks the lock, but any token change does. Which calls are `Spec.*` calls and which attributes are `[TypeAlias]`, `[Refined]`, `[Invariant]` or `[Clause]` is decided by what they bind to, as the prover decides it, so `Requires(...)` under `using static Verifiable.Contracts.Spec;`, `S.Requires(...)` under `using S = Verifiable.Contracts.Spec;` and an attribute used through a using alias are all part of the contract:

- A method, constructor or operator: return type, type parameters and constraints, the full parameter list (names, types, defaults), every `Spec.*` call in the leading contract block in order (condition, `because`, `clause`), and `[TypeAlias]`, `[Refined]` and `[Invariant]` attributes (`Clause = Spec.Technical` included). A method marked `[Invariant]` also contributes its body, because there the body is the predicate.
- A property or indexer: its type (and an indexer's parameter list) and the leading contract block of each accessor.
- A partial method, property or indexer: both parts. The contract block comes from the part with the body; attributes and parameter lists come from both, so an `[Invariant]` on the defining part locks the body of the implementing part.
- A type: its `[TypeAlias]`, `[Refined]` and `[Invariant]` attributes (predicate, reason, `Clause`), the `IsValid` method of an alias or refinement, and members marked `[Invariant]`, across all parts of a partial type. `[Clause]` attributes on the type, on its record parameters and on its fields are hashed too; on a property they are part of the property's hash.

A contract also means what the code it names means, so the hash covers that too, read through the compiler:

- Attributes that change whether and how the member is checked: every `Verifiable.Contracts` attribute on it (`[PureAxiom]`, `[Unverifiable]`, `[AnyValidResult]`, `[CheckedArithmetic]`, `[UncheckedArithmetic]`, `[Verifiable]`, ...), and `[Verifiable]`, `[Unverifiable]`, `[VerifiableCandidate]`, `[CheckedArithmetic]`, `[UncheckedArithmetic]` and `[GeneratedCode]` (which takes code out of `[assembly: Verifiable]`) on it, on its containing types and on the assembly.
- Every method, operator, property or constructor of the project that the contract refers to, followed transitively (with a cycle and depth guard): its signature, its own contract block and attributes, and the body the prover expands into the contract: an expression body, a body that is the contract block and one `return`, or a getter that is one expression. A helper with a longer body is used through its contract only, so that body stays free.
- The value of each `const` field and enum member reached, the members and values of each enum used (as a value or a parameter type), the initializer of each `static readonly` field (a `Regex` pattern), and the `[ValueTable]` rows behind a generated `For` lookup.
- The rules of every type of the project the contract uses, because the prover assumes them of the parameters and the receiver and checks them of the result: the parameter, return and receiver types (of the member and of each helper), types named in the contract, and the element types of arrays, tuples, `Nullable<T>`, collections and other generic types. A type's rules are what its own entry hashes (`[TypeAlias]` / `[Refined]` and `IsValid`, `[Invariant]` members, `[Clause]` links, its `Verifiable.Contracts` attributes) and the helpers they call; the walk goes on through its base type and the types of its fields and properties, with a cycle guard. A type with no rules adds nothing, so a plain record can gain a field freely, but giving it an `[Invariant]` changes the hash of every contract that uses it.

So making a helper `=> true`, raising a limit constant, weakening the `IsValid` of a parameter's type, or adding `[PureAxiom]` or `[GeneratedCode]` to the locked method is `VER405`. Members that exist only in generated files, and attributes applied there, are not followed (the CLI and the build may run different generators). A type with a contract of its own (an alias, a refinement, an invariant) is also locked as its own entry, so editing its rules reports that entry and each locked member that uses it; members of other assemblies are not followed.

The method body after the contract block (including `Spec.LoopInvariant` and `Spec.Decreases`) stays free. Changing a parameter type or adding a parameter changes the documentation ID; when exactly one other overload of that name exists the build reports it as a changed contract (`VER405`), otherwise the member counts as missing (`VER406`).

The lock gives three errors (see [section 10](#10-diagnostic-reference-ver001ver411)):

- `VER405`: a locked contract changed. It names the member and clause, shows the expected and actual hash, and points at the contract block.
- `VER406`: a locked member no longer exists. It points at the lock entry.
- `VER407`: the lock file is malformed (bad JSON, duplicate symbol, bad hash, bad version), is a format 1 or 2 lock, or is one of several lock files.

**The CLI.** The pipeline writes the lock after it emits code:

```
verifiable-query lock <project-or-dir> [--out verifiable.lock.json] [--symbols <pattern>]
verifiable-query lock <project-or-dir> --check [--out verifiable.lock.json] [--symbols <pattern>]
```

Without `--check` it writes the lock for every member that has a contract (sorted, deterministic, same hashes the analyzer computes). With `--symbols` (a documentation ID or display name, `*` as wildcard, repeatable) it refreshes only the matching entries and keeps the rest. Both modes print the R12 envelope (`schema` `verifiable-query/lock@1`, `command`, `status`, `exitCode`, schema in `docs/schemas/lock.v1.schema.json`) and `mode` (`write` or `check`). Writing prints `locked` (entries now in the file) and `refreshed`, with `file`, and status `proved`. With `--check` it prints `{ ..., "mode", "locked", "changed": [ { "symbol", "display", "clause", "expected", "actual", "file", "line" } ], "missing": [...], "unlocked": [...] }` and its `status` is `refuted` with exit `1` on any change or missing member (`unlocked` lists contracts not in the lock and is informational). Exit `3` (`input_error`) for a load error, a missing lock with `--check`, or a malformed lock; with `--format json` that error is the `query` error document.

**Older locks.** Each format's hashes cover more than the one before: format 2 added helpers, constants and checking attributes; format 3 added the rules of the types a contract uses, `[GeneratedCode]`, indexers, both parts of a partial member, and `Spec` calls and constraint attributes written through `using static` or a using alias. Hashes of different formats cannot be compared, so a format 1 or 2 lock gives one `VER407` (and exit `3` from `lock --check` or `lock --symbols`) instead of a `VER405` for every entry. Check that the locked contracts and the helpers they use are still the approved ones, then rewrite the whole file with `verifiable-query lock <project>`.

**Limits.** The lock is only as strong as who can write it: keep `verifiable.lock.json` out of the body author's reach (for example a CODEOWNERS rule). The CLI lists members in every source file except the Verifiable generators' own output; a hand-written `*.g.cs` or `<auto-generated>` file is not skipped.

### Attestation (`verifiable-query attest`)

```
verifiable-query attest <project-or-sln-or-dir> [--out attestation.json] [--z3 <path>] [--rlimit <n>]
```

A build can be told to skip the checks: `<RunAnalyzers>false</RunAnalyzers>`, `<NoWarn>VER107</NoWarn>` (which hides the report of every other weakening), an `.editorconfig` severity, a third-party `DiagnosticSuppressor`. `attest` gives a release one record that it was verified cleanly. It compiles the sources in process, like `check`, with only the Verifiable analyzers and generators, so none of those settings applies, and it proves with the project's own `VerifiableClosedEnums`, `VerifiableNonDefaultImmutableArrays`, `VerifiableRequireOneAnswer` and `VerifiableMaxSpecClauses`. Separately it reads the project file, every `Directory.Build.props` and `.targets` above it, its ruleset and its `.editorconfig` / `.globalconfig` files, and judges them by the same rules as `VER107`. A solution attests each of its projects, except test projects (those that reference `Microsoft.NET.Test.Sdk` or set `IsTestProject`).

It fails (exit 1, `refuted`) on any finding: a setting, `#pragma` or `[SuppressMessage]` that weakens a check, `<RunAnalyzers>false</RunAnalyzers>` or `<RunAnalyzersDuringBuild>false</RunAnalyzersDuringBuild>`, `VerifiableAllowWeakenedProofs` or `VerifiableAllowMissingZ3`, a hole (`VER408`), a changed locked contract (`VER405`-`VER407`), a clause of `verifiable.clauses.json` that no checked construct carries (`VER402`), a refuted proof or any other Verifiable error. With only undecided proofs (`VER103`, `VER106`) it exits 2, for code that does not compile 3, and without Z3 4. Each finding is listed in `findings` and on standard error.

The attestation (schema `verifiable-query/attest@1`, [`docs/schemas/attest.v1.schema.json`](schemas/attest.v1.schema.json)) is written to `--out` or standard output, also when attest fails. It records the Verifiable.NET version and the name, version and SHA-256 of each Verifiable.NET assembly that ran; the Z3 version and the SHA-256 of its executable (and any `libz3` it loads); for each project the SHA-256 of every source file, the checking properties used, every verified method, every `[PureAxiom]` and every `[Unverifiable]` type or member (by documentation ID, file and line), the clause coverage, and the lock file with its hashes; the findings; and `subjectDigest`, one SHA-256 over the tool, solver and project records. The same sources, settings and tools give the same bytes on every run and in any folder (paths are relative to the target's folder, with `/`): no time stamp, no machine path.

**Limits.** The project files are scanned, not evaluated: a setting under any `Condition` counts, and a property passed on the command line (`-p:RunAnalyzers=false`) is not seen, so attest the build configuration you ship. The attestation records hashes; it is not signed. Sign it, or store it where the build cannot rewrite it, to make it evidence.

### Holes: bodies not written yet

A hole marks a body the LLM still has to write. `throw new NotImplementedException()` breaks the no-throw rule, and an empty body gives a misleading proof failure; a hole does neither:

```csharp
public static Result<Schedule, BookingError> Book(Schedule s, Booking b)
{
    Spec.Ensures<Result<Schedule, BookingError>>(r => r.IsSuccess == !s.Overlaps(b), "No double booking.", clause: "C3");
    return Spec.Hole<Result<Schedule, BookingError>>("C3");
}
```

A `void` method uses the statement form, `Spec.Hole("C3");`. The `clause` argument is optional, must be a constant, and is checked like any other clause ID (`VER401`, `VER404`).

- **It compiles, and fails the build.** Every hole is a `VER408` error, in Debug and Release alike: `HOLE: method `Schedule.Book(Schedule, Booking)` has an unfilled body for clause C3: <clause text>`. At run time `Spec.Hole` throws `InvalidOperationException("Unfilled Spec.Hole for clause C3")`; the analyzer does not report `VER005` for it.
- **It is never proved.** A method that contains a hole is skipped by the prover: none of its contracts is checked, nothing is reported as proved, and `verifiable-query ask` on it is an error (exit `3`), not a proof. Callers of the method still use its contract as usual.
- **A hole is a mention, not coverage.** It does not satisfy `VER402`. In the `clauses` report it appears as a construct of kind `hole`, and its clause is listed in `unfilledClauses`.
- **The work list.** With `VERIFIABLE_AGENT=1`, each `VER408` message ends with one line, `<verifiable-hole>{...}</verifiable-hole>`. `verifiable-query holes <project-or-dir> [--manifest <path>] [--out <file>]` prints the R12 envelope (`verifiable-query/holes@1`: `schema`, `command`, `status`, `exitCode`, `count`, and `holes`, the records in file and line order, `[]` when there are none). Status `refuted` with exit code `1` if there is any hole, `proved` and `0` if none, `3` (`input_error`) for a load error. Each record in `holes` is:

```json
{"rule":"VER408","symbol":"M:Bookings.Schedule.Book(Bookings.Schedule,Bookings.Booking)","signature":"public static Result<Schedule, BookingError> Book(Schedule s, Booking b)","file":"Bookings.cs","line":12,"clause":"C3","clauseText":"A booking never overlaps an existing one.","contracts":[{"kind":"Ensures","text":"Spec.Ensures<...>(r => ..., \"No double booking.\", clause: \"C3\")","because":"No double booking.","clause":"C3"}]}
```

`symbol` is the documentation ID. `clause` and `clauseText` are `null` when the hole has no clause or there is no manifest. `contracts` are the `Spec.*` calls in the method's leading contract block, in order, with their `because` and `clause`.

## 13. Contract export (`verifiable-query export`)

Tools outside C# (the round trip to ACE, SQL `CHECK` generation, UI messages, change-impact comparison) read the contracts from one stable JSON document. They do not parse C#.

```
verifiable-query export <project-or-dir> [--out contracts.json] [--limit n] [--offset n | --cursor c]
verifiable-query export --project App.csproj | --file File.cs [...]
```

It reads the sources and does not run the prover. It prints the document, at most `--limit` entries (default 50, largest 1000) with `page.nextCursor` for the next page. `--out` writes **every** entry, unpaged, to a file. Exit code `0`, or `3` for a load error. The same source gives the same bytes every time: UTF-8 without a byte order mark, LF line breaks, fixed property order, two-space indent, no timestamps, and file paths relative to the project folder (the current folder for `--file`) with `/`. Only the Verifiable generators' own output is skipped; a hand-written `*.g.cs` file is exported like any other, so `impact`, `pack`, `list`, `ask` and `fix` see it too.

The format is **`verifiable-query/export@1`**, described by the JSON Schema [`docs/schemas/export.v1.schema.json`](schemas/export.v1.schema.json). A change that breaks readers gets a new version (`export@2`); adding an optional property does not.

```json
{
  "schema": "verifiable-query/export@1", "command": "export", "status": "proved", "exitCode": 0, "file": null,
  "contracts": [
    {
      "symbol": "Rates.Price(Stay)", "kind": "requires", "clause": "C2", "reason": "Stays are short.",
      "text": "Spec.Requires(s.Nights >= 1 && s.Nights <= 30, \"Stays are short.\", clause: \"C2\")",
      "result": null, "guard": null,
      "expr": { "op": "and", "type": "bool", "left": { "op": "ge", "...": "..." }, "right": { "op": "le", "...": "..." } },
      "file": "Rates.cs", "line": 21
    }
  ],
  "page": { "offset": 0, "limit": 50, "returned": 1, "total": 1, "nextCursor": null }
}
```

**Entries** (`contracts`) are sorted by `symbol`, then `file`, `line` and `kind`. Each has `symbol` (`Type.Member(param types)` for a method contract, `Type` for a type rule, `Type.Member` for an invariant), `kind`, `clause`, `reason` (the `because` or description text), `text` (the contract as written, on one line), `result` (the name an `Ensures` lambda gives the return value), `guard`, `expr`, `file` and `line` (1-based). `clause`, `reason`, `result` and `guard` are `null` when absent.

**Dependencies.** A contract whose meaning depends on more than its text has an optional `dependencies` array (omitted when empty): `{kind: "constant", name, type, value}` for a source constant it names, `{kind: "helper", name, params, text, body, dependencies}` for a helper it calls (`body` is the expression tree when the helper is a single expression, else `null`), and `{kind: "valueTable", name, text}` for a `[ValueTable]` lookup (`text` is the rows). `verifiable-query impact` uses them to compare what contracts mean, not only what they say.

| `kind` | `expr` is | `guard` is |
| --- | --- | --- |
| `requires`, `ensures` | the condition (for `Ensures<T>(r => ...)` the lambda body, with `r` as `result`) | the condition of `RequiresWhen` / `EnsuresWhen`, else `null` |
| `loopInvariant` | the invariant condition | `null` |
| `decreases` | the measure (an integer expression) | `null` |
| `invariant` | the body of the `[Invariant]` method or property | `null` |
| `typeAlias`, `refined` | the body of the type's `IsValid(T value)` | `null` |

**Expression nodes.** Every node is an object `{"op": ..., "type": ...}`, where `type` is the C# type of its value. The children are:

| `op` | Properties | Meaning |
| --- | --- | --- |
| `and`, `or`, `eq`, `ne`, `lt`, `le`, `gt`, `ge`, `add`, `sub`, `mul`, `div`, `mod`, `bitAnd`, `bitOr`, `xor`, `coalesce`, `implies` | `left`, `right` | binary operators; `implies` is `Spec.Implies` |
| `not`, `neg` | `operand` | `!x`, `-x` |
| `isNull`, `notNull` | `operand` | `x is null`, `x is not null` |
| `cast` | `operand` | `(T)x` (`type` is the target type) |
| `cond` | `test`, `then`, `else` | `a ? b : c` |
| `forall`, `exists`, `sum` | `variable`, `from`, `to`, `body` | `Spec.ForAll(from, to, variable => body)` (or `Spec.Exists`, `Spec.Sum`); `from` inclusive, `to` exclusive |
| `lambda` | `variable`, `body` | `x => body`, such as the predicate of `items.Count(x => ...)` (a call argument) |
| `member` | `name`, `target` | `target.Name` |
| `index` | `target`, `index` | `xs[i]` |
| `call` | `method` (`Type.Name`), `target` (instance calls, else `null`), `args` | a method call |
| `const` | `value` | a literal, as text (`"0"`, `"true"`, `"null"`) |
| `param`, `local`, `result`, `name` | `name` | a parameter, a local, the return value, or any other name |
| `static` | `name` | `Type.Member`, such as `int.MaxValue` |
| `csharp` | `text` | a form with no node yet, kept as source text on one line (never dropped) |

Patterns become ordinary predicates: `value is { Length: >= 1 and <= 100 }` is `and(notNull(value), and(ge(Length, 1), le(Length, 100)))`.

**Same trees in the cross-assembly metadata.** The `[assembly: VerifiableContractMetadata(...)]` attribute that `ContractMetadataGenerator` emits has a property `ExprTree` with the same expression tree (compact JSON, same `op` nodes) for each exported contract. Both come from one builder, `src/Verifiable.Analyzers/ContractTree.cs`, compiled into the generators and the query tool, so they cannot drift. The attribute keeps its C# `Expression`, which the prover reads; `ExprTree` is for other tools. In the metadata the `When` forms are one `implies` node (the export keeps `guard` separate), `Body` entries (a helper's definition) appear only there, and `[MapTo]` metadata has no `ExprTree`.

## 14. One-answer check (`[AnyValidResult]`, `VerifiableRequireOneAnswer`)

A weak contract lets a generated body pick any answer and the proof still passes. The one-answer check asks Z3, for each method with a `Spec.Ensures`: is there an input where two different results both meet the contract (and the `Spec.Requires`)? If not, the contract is **fixed**: any body that passes is correct. If so, it is **open**, and the gap goes back to the spec author as a question.

```
verifiable-query one-answer <project-or-dir> [--out report.json] [--symbol pattern] [--timeout ms]
```

It prints the R12 envelope (`verifiable-query/one-answer@1`: `schema`, `command`, `status`, `exitCode`, schema in `docs/schemas/one-answer.v1.schema.json`) with `procedures`, an array sorted by symbol. Each entry has `symbol` and `status` (the per-procedure word below, not the envelope status):

| `status` | Meaning |
| --- | --- |
| `fixed` | One answer for every input. |
| `open` | Not fixed. `input` gives the parameter values and `results` the two different results that both meet the contract. |
| `openAllowed` | Open, but the method is marked `[AnyValidResult("why")]`; `reason` is the text. `input` and `results` are still shown. |
| `inconclusive` | Z3 timed out, the result type cannot be compared, or it holds a collection whose difference may not be real (a dictionary or set, whose `Count` the model does not tie to its keys; or a collection inside a record or another collection, compared by reference). `reason` says which; `input` and `results` are shown when a difference was found. |
| `noContract` | No `Spec.Ensures` on the result, so there is nothing to check. Void methods are skipped. |

`clauses` lists the clause IDs on the method's `Spec.Ensures`. `--symbol` takes a substring of `Type.Method` or a `*` glob. The envelope status is `proved` (exit `0`) when no method is open and unmarked, `refuted` (`1`) when one is, `input_error` (`3`) for a load or compile error. An `inconclusive` method does not change the exit code. Results are compared structurally for ints, bools, decimals, strings, records and tuples. A result that is an immutable collection is compared by its items (#202): an `ImmutableArray`, `ImmutableList`, `ImmutableStack` or `ImmutableQueue` by its length and its items in order (two default arrays are the same), an `ImmutableDictionary` by its keys and values, an `ImmutableHashSet` by its members. So such a method can be `fixed` or, for a sequence, `open`; a dictionary or set found to differ is `inconclusive`. The issue asks for `open` on maps and sets too; that needs reasoning about cardinality (a set's `Count` is the number of members), which the model lacks: it keeps `Count` and the membership array apart, so a second "result" the solver invents may be one no real dictionary or set has. `fixed` is still sound for them, so only the `open` verdict is withheld. A `Result<T, TError>` is the same answer when both succeed with equal values or both fail with equal errors. Only the return value is checked, not `out` parameters or state.

```csharp
[AnyValidResult("Any free slot is fine; the caller does not care which.")]
public static int PickSlot(int n) { ... }
```

**Build option.** The check can be slow, so it is off by default. Set `<VerifiableRequireOneAnswer>true</VerifiableRequireOneAnswer>` (or `-p:VerifiableRequireOneAnswer=true`, for example in CI) and the Z3 analyzer runs it for each `[Verifiable]` method with a `Spec.Ensures`: an unmarked open method is `VER410` (error, with the counterexample), an undecided one is `VER411` (warning). A method that is `fixed` or marked produces nothing. CI runs this on the samples (`dotnet build Verifiable.Samples.slnf -p:VerifiableRequireOneAnswer=true --no-incremental`), so every sample method with a result postcondition is `fixed`, or marked, or a `VER411` warning for a collection result. `src/Verifiable.Core` sets the property in its own project file, so every build of the kernel runs the check (and, with warnings as errors, a `VER411` would stop that build); all its methods fix one answer. Do not set the property on the whole solution: other projects have open methods.

## 15. Dated rules, migrations, effects and model tests

These features are described in full in [`docs/agents.md`](agents.md), because they are mostly used by spec pipelines and agents. In short:

| Feature | What it gives you | Diagnostics | Details |
| --- | --- | --- | --- |
| `[ValueTable]` / `[ValueTable<T>]` | Rows of a value keyed by a "from" date on a `static partial class`. The generator writes a `[Verifiable]` `For(DateOnly)` lookup whose contracts give the value for each range, so callers prove against the table. | `VER204`, `VER205`, `VER206` | [Dated rules and value tables](agents.md#dated-rules-and-value-tables-valuetable-effectivefrom) |
| `[EffectiveFrom("yyyy-MM-dd", Rule = "Name")]` | Versions of a rule, each an ordinary method proved on its own. A generated `Name(DateOnly asOf, ...)` calls the version in force. Its contract requires a date on or after the first version and repeats each version's `Requires` and `Ensures`, guarded by its dates. | `VER207` | as above |
| `[Migration(Drops = new[] { "..." })]` | A static mapping from old types to a new one, proved for every valid old value: every new invariant must hold, and every old field must be read or listed in `Drops`. A migration may not have `Spec.Requires`. | `VER112`, `VER113`, `VER114` | [Proved migrations](agents.md#proved-migrations-migration) |
| `[Effects]` | A partial interface of `void` effects. The generator writes a closed union of effect records, factories for verified code, and `Handle` / `HandleAll` for the shell, so an unhandled effect does not compile. An effect may not have a default body. | `VER208`, `VER209` | [Effects for the outer shell](agents.md#effects-for-the-outer-shell-effects) |
| `Verifiable.Testing.DomainModel<TDb, TState>` | Random command sequences run against the pure model and the database, with crashes and duplicate deliveries injected, comparing the two after every step. | | [Model-versus-database tests](agents.md#model-versus-database-tests-domainmodel) |

The generated lookup and dispatcher bodies are not analysed; they are trusted to meet the contracts the generator writes for them (see [The Trusted Core](trusted-core.md#what-is-still-trusted-not-proved)). Their contracts are exported to other assemblies like any other.
