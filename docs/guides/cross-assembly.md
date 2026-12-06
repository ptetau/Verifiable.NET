# Cross-assembly contracts

A verified library carries its contracts with it. A project that references the library proves its own calls against them.

- [How it works](#how-it-works)
- [Code the library checked](#code-the-library-checked)
- [What is exported](#what-is-exported)
- [Contracts that cannot be exported](#contracts-that-cannot-be-exported)
- [Type rules that cannot be exported](#type-rules-that-cannot-be-exported)
- [Properties of types from other assemblies](#properties-of-types-from-other-assemblies)
- [Constructing types from other assemblies](#constructing-types-from-other-assemblies)
- [Equality, `with` and deconstruction across assemblies](#equality-with-and-deconstruction-across-assemblies)
- [Arithmetic mode](#arithmetic-mode)
- [Older libraries and older analyzers](#older-libraries-and-older-analyzers)
- [The metadata, in detail](#the-metadata-in-detail)

## How it works

1. The library references `Verifiable.NET` (which includes `Verifiable.Generators`). At build, the generator writes `[assembly: VerifiableContractMetadata(...)]` attributes into the library.
2. A project that references the library, and also uses `Verifiable.NET`, reads those attributes and proves its calls against them with Z3.

Nothing else to set up. It works the same for a project reference and a NuGet package.

The export and import are tested against the CLR: a differential suite generates a library and a caller, runs them, and checks that the caller's verdict matches what the run did, in all three arithmetic modes. See [The Trusted Core](../trusted-core.md#what-is-still-trusted-not-proved).

A library built **without** `Verifiable.Generators` has no exported contracts. Verified code cannot rely on it:

- a call into it is refused (`VER006`, and `VER101` by the prover);
- a construction of one of its types, a read of a property with a hand-written getter, and a use of a static member are refused (`VER101`): see [Code the library checked](#code-the-library-checked);
- a helper whose body cannot be seen is not expanded inside a contract (`VER101`).

## Code the library checked

A caller is proved as if each call returns normally with a value of its declared type. That is only true of code that was checked, so the prover relies on code of another assembly only when that assembly's metadata records it as checked (#250).

The generator writes a `Checked` entry for each method, accessor, operator and constructor that its own build's analyzer checks: `[Verifiable]` code, not `[Unverifiable]`, abstract, extern or `[PureAxiom]`. A constructor also needs every field and property initializer it runs to be `[Verifiable]`. Each type gets one entry for its static initialization (its static constructor and static field initializers), when that code is `[Verifiable]` or there is none. A method that was not checked is a `VER101` error in the library's own build, so a library whose build passed carries the entry only for checked code.

It writes no `Checked` entry at all when the build may pass without checking:

- the Verifiable analyzers are not known to run (the `VerifiableAnalyzersReferenced` build property, which the package sets, is missing);
- `<RunAnalyzers>false</RunAnalyzers>` or `<RunAnalyzersDuringBuild>false</RunAnalyzersDuringBuild>`;
- `<VerifiableAllowWeakenedProofs>true</VerifiableAllowWeakenedProofs>` or `<VerifiableAllowMissingZ3>true</VerifiableAllowMissingZ3>`.

In the calling assembly, each use of the library's code needs the entry:

| Use | Needs the entry of |
| --- | --- |
| A call, or an operator or conversion the compiler calls | The method, and the type's static initialization for a static method |
| `new T(...)`, also with an object initializer | The constructor and the type's static initialization |
| A property read, or an assignment through an accessor | The accessor (an auto-property's or positional record property's accessor needs none: the compiler wrote it) |
| A static field or property | The type's static initialization |

A missing entry is a `VER101` at that use, naming the member. A call inside a contract needs none: contracts are compiled out, so it means only the callee's exported body.

Never needed: framework members (the [framework manifest](../trusted-core.md#what-is-still-trusted-not-proved) decides them), `Verifiable.Contracts`, the generated type aliases and refined types, `[PureAxiom]` members, members the compiler wrote (a record's `Equals`, `ToString`, `Deconstruct`, an auto-property's accessors, a struct's implicit parameterless constructor), enums and delegates.

So a caller is refused when the library:

- is not `[Verifiable]` (its code was never checked);
- was built without the Verifiable analyzers, with checks weakened, or before #250 (rebuild it with this version);
- has a member that is `[Unverifiable]`, or a constructor whose initializers are not `[Verifiable]`.

## What is exported

| Exported | Effect in the calling assembly |
| --- | --- |
| `Spec.Requires` / `Spec.RequiresWhen` of members other assemblies can call | Checked at each call. |
| `Spec.Ensures` / `Spec.EnsuresWhen` | Assumed after each call. |
| Bodies of externally accessible `[Verifiable]` and `[Ghost]` helpers | Expanded inside contracts. |
| `[Invariant]` members and `[TypeAlias<T>]` / `[Refined<T>]` `IsValid` predicates | Assumed for values received; checked where the caller hands a value on (a call's argument or receiver, a return value), as in [contracts](contracts.md#where-type-rules-are-assumed-and-checked). A type alias's `From(value)` is checked against `IsValid`. |
| `[MapTo]` projections | Used as in the library. |
| Constructor preconditions | Checked at `new`, and at a base call (`: base(...)`, or a primary constructor's `record D() : Base(0)`). |
| Constructor postconditions | Assumed about the object built. |
| What each constructor sets each stored member to | See [Constructing types](#constructing-types-from-other-assemblies). |
| Operators, conversions, generic methods, and the members, constructors and type rules of generic types | See [Generics](generics.md#generics-across-assemblies). |
| Members written by the Verifiable generators: a `[ValueTable]` class's `For(DateOnly)` and an `[EffectiveFrom]` rule's dispatcher | A caller must meet the date and version preconditions and may rely on the version's postconditions. |
| `[PureAxiom]` members | Their `Spec.Requires` and `Spec.Ensures`, never their body. |

## Contracts that cannot be exported

A contract is exported as a self-contained C# expression. It can only use what other assemblies can see.

```csharp
[Verifiable]
public static class Library
{
    private static bool IsSmall(int x) => x > -1000 && x < 1000;

    public static int Twice(int x)
    {
        Spec.Requires(IsSmall(x), "Small inputs only.");   // VER211: IsSmall is private
        Spec.Ensures<int>(r => r == 2 * x, "The result is double the input.");
        return x * 2;
    }
}
```

```text
warning VER211: The precondition "Small inputs only." of Library.Twice(int) cannot be exported
to other assemblies: it uses Library.IsSmall(int), which is private.
```

**A precondition that cannot be exported fails closed.**

- The library build reports `VER211` (a warning) at the precondition and says why.
- The metadata gets a marker in its place.
- A verified caller in another assembly is refused with `VER006`, naming the member and the reason. It is never proved against a weaker contract.
- Callers inside the library are not affected.

**A postcondition that cannot be exported is only dropped.** Callers in other assemblies cannot rely on it. The library build reports `VER212` (info) and calls are not refused.

A precondition cannot be exported when:

- it uses a private helper, or an internal one without `[InternalsVisibleTo]` for the calling assembly;
- it uses a private constant whose value cannot be written out (such as `double.NaN`);
- it uses a member another source generator writes (a `[ValueTable]` class's `For`, for example: generators do not see each other's output);
- it is a constructor's precondition that reads the object being built;
- the member has `ref` / `in` / `out` parameters or a `ref` return (their contracts are not exported at all).

The same refusal applies when an exported precondition does not compile in the calling project, because it names something the caller cannot see.

**The fix:** make the helper public (or internal with `[InternalsVisibleTo]` for the caller), or write the condition inline.

```csharp
[Verifiable]
public static class Library
{
    public static bool IsSmall(int x) => x > -1000 && x < 1000;

    public static int Twice(int x)
    {
        Spec.Requires(IsSmall(x), "Small inputs only.");
        Spec.Ensures<int>(r => r == 2 * x, "The result is double the input.");
        return x * 2;
    }
}
```

### Property accessors

Preconditions on property accessors (`get`, `set`, `init`) are not exported. Reading or setting such a property from another assembly is refused, for a static property too.

They are not checked inside the library either:

- a read through a getter with preconditions is `VER101`;
- an assignment through an `init` / `set` accessor with preconditions is `VER101`, in an object or `with` initializer too;
- assigning a property that is not a stored field (an `init` or `set` with a body) is `VER101`, as the model does not follow accessor code.

Put such a check on a constructor or a method. From another assembly, go through a plain public `[Verifiable]` method with the same preconditions.

### Why `VER211` is only a warning

The refusal in the caller does not depend on it. Lowering or suppressing `VER211` hides a message, not a proof gap, so the suppression audit (`VER107`) does not watch it. Suppressing the caller's `VER006` is watched like any other error.

## Type rules that cannot be exported

A `[TypeAlias<T>]` `IsValid` or an `[Invariant]` cannot be exported when it uses a private helper or field, or when the `[Invariant]` member itself is private. The rule is then marked on the type.

- Code in another assembly is refused with `VER006` where it **makes** a value of the type, or of a type derived from it: `new`, `with`, and a type alias's `From`. The library's methods assume every value they receive keeps the rule, and nothing in the caller could check a new one.
- Values **received** from the library can still be passed back. The rule is simply not assumed in the caller.
- The library build reports `VER211` at the rule. It reports `VER212` instead when other assemblies cannot construct the type at all (no constructor or settable member they can reach), since for them the rule is only a fact they may not rely on.
- A rule that is missing from the metadata, or does not compile in the caller, is treated the same way.

A computed property of a `[Verifiable]` type whose value cannot be exported (its getter uses a private helper, or is not one expression) is marked too. Callers do not take it for a stored field: reading it from another assembly is refused.

## Properties of types from other assemblies

A property read from another assembly is treated as a **stored field** only when the compiler wrote its accessors:

- an auto-property (`{ get; init; }`, `{ get; set; }`);
- a positional record property.

These are recognised by `[CompilerGenerated]` on the getter and setter. The attribute is trusted: writing it by hand on an accessor misleads the prover.

Everything else runs code the model cannot see:

| Property | How it is read |
| --- | --- |
| A virtual or abstract property | Not a field: a type derived elsewhere may compute it. |
| An expression or block body, a field-backed or `field`-keyword getter, a hand-written setter, when the assembly is `[Verifiable]` and exported the body | The body is followed. |
| The same, with no exported body | Each read is a fresh value of the property's type. Nothing is known about it, and two reads are not assumed equal: the getter may read state the model does not hold. |

- Read such a property once into a local to reason about one value.
- Assigning such a property, in an object initializer too, is `VER101` when the type has stored fields.
- A getter the library did not record as checked (a library that is not `[Verifiable]`) is refused (`VER101`) before any of this: it may throw. See [Code the library checked](#code-the-library-checked).
- Framework members with their own models keep them: `string.Length`, collection `Count` / `Length`, `Nullable<T>.Value`, the calendar types.

## Constructing types from other assemblies

A constructor of another assembly is a signature only. Its body, the member initializers and what the compiler synthesized are IL the analyzer does not read. So `new T(...)` of such a type assumes nothing about what the constructor did.

When the type is in `[Verifiable]` scope in its library, the generator exports, for each constructor other assemblies can call, what it sets each stored member (field or auto-property) to, as an expression over its parameters. It follows:

- positional record parameters;
- member initializers. An explicit property declaration such as `public int X { get; } = X + 1;` in `record Q(int X)` takes its initializer, not the parameter;
- `: this(...)` and `: base(...)` calls into the same assembly;
- a body of `Spec.*` contracts followed by `member = expression;` assignments. A later assignment may read an earlier member.

Anything else in the body makes **the whole constructor unknown**: a call statement, a branch, a local, assigning a property with a hand-written setter, passing `this`, or a right-hand side that changes something (`A = x++; B = x;`, `A = (x = 5)`, a `ref` or `out` argument, a call to code that is not `[Verifiable]` or `[PureAxiom]`).

An initializer that cannot be exported (it calls a private helper) makes only **its own member** unknown.

In the calling assembly:

| Case | Result |
| --- | --- |
| A member with an exported value | It takes that value. The value's checks (overflow, division) apply at the `new`. |
| A member with no exported value | A fresh unknown value, new for each construction. |
| A type from a library that is not `[Verifiable]`, or was built without the analyzers or before #250 | `VER101`: its constructor was not recorded as checked, and may throw. See [Code the library checked](#code-the-library-checked). |
| Object-initializer assignments to stored properties (`new T { X = 3 }`) | They still set the property. |
| `new S()` on a struct with no parameterless constructor | All zeros. It runs no code. |
| Framework types with their own models (strings, collections, the calendar types), `[TypeAlias]` / `[Refined]` types, `Verifiable.Contracts` types | Unchanged. |

## Equality, `with` and deconstruction across assemblies

Each of these runs code in the other assembly. It is modelled only when the library exported a marker saying the compiler wrote that code.

| Operation | Modelled when the library exported | Requirements on the type | Otherwise |
| --- | --- | --- | --- |
| `==`, `!=`, `Equals` on a record or struct (also as a field of a tuple or record) | An `Equality` marker naming exactly the fields visible to the caller | A sealed record (or a record struct) in `[Verifiable]` scope; no base record; no hand-written `Equals` or `EqualityContract`; no state other assemblies cannot see (a private field or auto-property, a `field`-keyword property, a field-like event, a captured primary-constructor parameter) | `VER101`. Compare the fields instead. |
| `with` on a record class | A `Copy` marker | A sealed `[Verifiable]` record; no base record; no hand-written copy constructor | `VER101`. |
| `with` on a record struct | Nothing needed | It is a plain copy. | |
| Deconstruction (`var (a, b) = r;`) | A `Deconstruct` marker. Each part is the stored property named like the parameter. | A sealed record or record struct in `[Verifiable]` scope; no base record; no hand-written `Deconstruct`; positional properties others can see | `VER101`. Read the properties. |

The reason for the equality rule: a record's `Equals` also compares private fields, or may be written by hand.

## Arithmetic mode

A library's contracts are read in the arithmetic mode they were written in. See [Arithmetic modes](numbers.md#arithmetic-modes).

| Library code | Metadata | Read by callers as |
| --- | --- | --- |
| `[UncheckedArithmetic]` | `Arithmetic = "Unchecked"` | Wrapping arithmetic. |
| Built with overflow checks on (`<CheckForOverflowUnderflow>`) | `Arithmetic = "Checked"` | Checked arithmetic. |
| Anything else | Nothing | The default mode. |

## Older libraries and older analyzers

The format is built so that a version mismatch is never more permissive.

- **An older analyzer reading new metadata.** A precondition marker is an ordinary `Requires` entry whose expression is `false`. An analyzer that does not know the marker cannot prove any call against it (it reports `VER102`). It ignores entries it does not know and keeps its old behaviour.
- **This analyzer reading an older library.** A library built before #250 has no `Checked` entries, so no code of it is relied on: its calls, constructions, hand-written getters and static members are refused (`VER101`). Rebuild it with this version. Its contracts and markers are read as before otherwise.
- **An older analyzer reading new metadata.** It does not know `Checked` entries and skips them, keeping its old behaviour.
- **`[UncheckedArithmetic]` code from a library built before the `Arithmetic` property existed.** The entry is ambiguous (that library may have been built with overflow checks on), so it fails closed: its precondition refuses calls with `VER006`, its postcondition is not assumed, and its type rule refuses constructions. Rebuild the library to use it.

## The metadata, in detail

You do not need this to use the feature. It helps when reading a library's attributes or an [export](../reference/cli.md#export).

- A precondition marker is a `Requires` entry whose expression is `false`, with the reason in a `NotExported` property.
- A type rule marker is an `IsValid` or `Invariant` entry keyed on the type (`T:...`) with `NotExported`. An older analyzer skips it.
- A property marker is a `Body` entry whose expression compiles nowhere, with `NotExported`. An older analyzer does not mistake the property for a stored field because of it.
- Constructions are `Construct` entries; `Equality`, `Copy` and `Deconstruct` are markers on the type.
- Code the library checked is a `Checked` entry with the expression `true`, keyed on the member (`M:...`), or on the type (`T:...`) for its static initialization.

To read a project's contracts as JSON, use [`verifiable-query export`](../reference/cli.md#export).
