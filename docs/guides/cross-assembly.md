# Cross-assembly contracts

A verified library carries its contracts with it. A project that references the library proves its own calls against them.

- [How it works](#how-it-works)
- [Code the library checked](#code-the-library-checked)
- [Same Verifiable version](#same-verifiable-version)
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
- a construction of one of its types, a read of any of its properties, and a use of a static member are refused (`VER101`): see [Code the library checked](#code-the-library-checked);
- a helper whose body cannot be seen is not expanded inside a contract (`VER101`).

## Code the library checked

A caller is proved as if each call returns normally with a value of its declared type. That is only true of code that was checked, so the prover relies on code of another assembly only when that assembly's metadata records it as checked (#250).

The generator writes a `Checked` entry for each method, accessor, operator and constructor whose code its own build checks:

- `[Verifiable]` code, not `[Unverifiable]`, abstract, extern or `[PureAxiom]`, which the analyzer checks (a method it cannot check is a `VER101` error);
- a member the compiler wrote, when every member it calls is checked here or listed in the manifest of .NET members the prover models (#391): a record's `ToString` (its `PrintMembers` reads each public property and calls each value's `ToString`), `GetHashCode` and `Equals` (each field's own `GetHashCode` or `Equals`, and the base record's), `==`, `!=`, `Deconstruct` and clone. A call that depends on the runtime type of a value (a field of an unsealed class, an interface or a type parameter; `==` on an unsealed record) cannot be named, so such a member gets no entry. A record keeps only what the manifest lists: `record R(int A)` loses `ToString` (`int.ToString()` is not listed, because it reads the culture) and keeps `Equals` and `GetHashCode`; a record with a `FileInfo` field loses all three. A library built before checked-build format 11 must be rebuilt: a caller refuses its entries;
- a constructor only when every field and property initializer it runs is `[Verifiable]`, and every constructor of its base type is checked too (a constructor always runs one of them, `: base(...)` or the implicit `base()`), and so on up the chain.

Each type gets one entry for its static initialization (its static constructor and static initializers, of fields, properties and field-like events), when that code is `[Verifiable]` or there is none. A `[MapTo]` projection gets an entry only when every member it runs is checked or trusted: the target's constructor and static initialization, each source getter it reads, each target setter it sets. The generated members of a `[TypeAlias<T>]` or `[Refined<T>]` type get theirs from the generator that writes them, when the type's `IsValid` is checked and `T` is a .NET type; the members you write in its own part are recorded like any other. A caller models the generator's widening, relational operators and `From` by their meaning, without their bodies, only when the library's checked build records each of them as the generator's (a `Generated` entry, which the generator writes for exactly the members it emits) and it has the generator's exact signature (#305). A `From` or operator you write in the type's own part, with any parameters, is called as the code it is. Of a library built without Verifiable's generators or analyzers, a `[TypeAlias<T>]` type's operators are code like any other, and are refused (`VER101`).

A `CompilerWritten` entry marks each member the compiler wrote (an auto-property's or positional record property's accessor, a record's synthesized members), decided from the source. A caller uses it to treat the member as the language defines it (a stored property, a record's equality), never `[CompilerGenerated]`, which anyone can write.

The `Checked` entries count only in an assembly that also carries a `CheckedBuild` entry. `VerifiedBuildGenerator`, which ships in the Verifiable analyzers' own assembly, writes it only for a build that checks everything at full strength. Otherwise it writes a withheld entry in its place (`withheld:` and the reason), and a caller distrusts an assembly that carries one, even beside a positive entry. So the positive entry is missing when:

- the Verifiable analyzers' assembly is not in the build (removed from `@(Analyzer)`, or a library built before this version);
- `<RunAnalyzers>false</RunAnalyzers>`, `<RunAnalyzersDuringBuild>false</RunAnalyzersDuringBuild>`, or a design-time build (where `VerifiableIdeLiveProving=cache-only` skips proof);
- `<VerifiableAllowWeakenedProofs>true</VerifiableAllowWeakenedProofs>`, `<VerifiableAllowMissingZ3>true</VerifiableAllowMissingZ3>` or `<VerifiableScope>`;
- any Verifiable diagnostic is lowered or switched off: `<NoWarn>`, a ruleset, an `.editorconfig` or `.globalconfig` severity (also by category or in bulk), a `#pragma warning disable` or a `[SuppressMessage]`. This is the audit `VER107` runs, decided again by the generator, so switching `VER107` off does not hide it. The generator looks at every file and member, not only at `[Verifiable]` code as `VER107` does, and also in a library with no `[Verifiable]` code: the generators' errors (`VER201`, `VER202` for a `[TypeAlias<T>]` type they cannot complete) guard what the entry vouches for too (#305);
- another source generator adds a suppression of a Verifiable diagnostic: `VerifiedBuildGenerator` cannot see it, so the analyzers report `VER110`, an error that settings, pragmas and diagnostic suppressors cannot hide. That build fails, so no assembly ships with a positive entry (#358);
- the assembly has a `[ModuleInitializer]` that is neither `[Verifiable]` nor [trusted by hand](scope-and-adoption.md#code-the-runtime-runs-with-no-call): it runs before any code of the assembly that a caller calls;
- a property the generator decides from is hidden from it (taken out of `CompilerVisibleProperty`): `RunAnalyzers`, `RunAnalyzersDuringBuild`, `_SkipAnalyzers`, `DesignTimeBuild`, `VerifiableAllowWeakenedProofs`, `VerifiableAllowMissingZ3`, `VerifiableScope`, `VerifiableClosedEnums` or `VerifiableNonDefaultImmutableArrays`. A hidden property may have any value, so it counts as not checked;
- an option adds an assumption about the library's callers: `<VerifiableClosedEnums>true</VerifiableClosedEnums>`, `<VerifiableNonDefaultImmutableArrays>true</VerifiableNonDefaultImmutableArrays>`, or `verifiable.non_default_immutable_arrays = true` in an `.editorconfig` for any file. The library's code is then proved only for the values it assumes, and a caller in another assembly may pass others (an unnamed enum value, a default `ImmutableArray`);
- the source has a file at a Verifiable generator's output path (`Verifiable.Generators/Verifiable.Generators.<Generator>/...` or `Verifiable.Analyzers/Verifiable.Analyzers.<Generator>/...`), or a `[VerifiableContractMetadata]` attribute. Both were written by hand, since a generator never sees generated files. Both are `VER108`. A stamped file at that path is left out of analysis like generated code, so its members get no `Checked` entry either, and with either the build records nothing as checked. Its withheld entry then says so (`withheld:file-at-generator-path` or `withheld:hand-written-metadata`), and a caller believes none of its entries, `CompilerWritten` included, even if `VER108` is suppressed and the file carries a positive `CheckedBuild` entry of its own.
- the assembly is named `Verifiable.Contracts`, the name of the contracts library, whose `Spec`, `Result`, `Unit` and attributes the analyzers recognize by that name. This is `VER108` too, and the entry says `withheld:contracts-assembly-name`.

Whenever the build writes a withheld entry, it also reports `VER109`, a warning that names the reason and, where it can, the setting, diagnostic ID or file responsible (`VER107` stays silent for a weakening outside `[Verifiable]` files, so this is the library author's notice). The entry's value is the checked-build format and the Verifiable version. A caller believes the entry only when both are its own ([Same Verifiable version](#same-verifiable-version)), so a library built by another Verifiable is refused until it is rebuilt, and its `VER101` says so ("built with an older Verifiable (Verifiable version not recorded, checked-build format 14; this is version 0.5.0, which needs format 15)").

In the calling assembly, each use of the library's code needs the entry:

| Use | Needs the entry of |
| --- | --- |
| A call, or an operator or conversion the compiler calls | The method, and the type's static initialization for a static method or a member of an extension block |
| `new T(...)`, also with an object initializer | The constructor, and the static initialization of the type and of each of its base types |
| A property read, or an assignment through an accessor | The accessor |
| A static field or property | The type's static initialization |
| `==`, `!=` or `Equals` on a record or struct of the library, or one as a hashed key | The type's static initialization (besides its equality marker; its compiler-written `Equals` runs only the fields' own, which are checked here) |

A missing entry is a `VER101` at that use, naming the member. A call inside a contract needs none: contracts are compiled out, so it means only the callee's exported body.

Never needed: members of .NET (decided by the assembly's name and signing key, not by namespace; the [framework manifest](../trusted-core.md#what-is-still-trusted-not-proved) decides them), members of the `Verifiable.Contracts` assembly (by identity), `[PureAxiom]` members, a struct's implicit parameterless constructor (it is not in metadata: it zeroes the struct), enums and delegates.

So a caller is refused when the library:

- is not `[Verifiable]` (its code was never checked);
- was built without the Verifiable analyzers, with any check weakened or an assumption about callers added, or by another version (rebuild it);
- has a member that is `[Unverifiable]` (also a hand-written `[CompilerGenerated]` one), a constructor whose initializers or base constructors are not checked, or a record member that calls code that was not checked.

## Same Verifiable version

A project believes a library's record of checked code only when **both were built with exactly the same Verifiable package version**. Otherwise the library counts as not checked: each use of its code is `VER101`, which names both versions and says to rebuild the library.

- The version is the one stamped into the Verifiable analyzers' own assembly (its informational version, pre-release label included). No project setting changes it.
- A `+commit` suffix is left out. It is build metadata, which NuGet does not count as part of a package version. Two local builds that share a version string are told apart only by the checked-build format number.
- A library whose record names no version (built before this rule) is refused in the same way.

**The cost:** every Verifiable upgrade, a patch release included, means rebuilding each proved library with the new version. A library you cannot rebuild stays not checked until a build of it with your version exists.

Nothing of such a library is used to prove anything: its `Checked`, `Generated` and `CompilerWritten` entries, its exported preconditions, postconditions, bodies and invariants, and its type markers are all used only from a believed record. Its entries may still make a build refuse or report: a member it states a precondition for, or says it could not export, keeps that obligation, so unproved code that calls it or makes a delegate of it is still `VER008`.

Two cases follow from the rule:

- `verifiable-query` of another version than the project's package refuses what the build accepts. Use the tool version that matches the package.
- The analyzers and the generators must come from the same package version. With mixed versions, the record one writes is not the one the other believes.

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
- the member is a method with `ref` / `out` parameters or a `ref` return, or a constructor with `ref` / `in` / `out` parameters (their contracts are not exported at all). A method's `in` parameters are fine: its contract reads the value the caller passed, as a value parameter's (#271).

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

A partial property is neither, even when its declaring part (`partial int X { get; }`) looks like an auto-property: its accessors are written in the implementing part.

These are recognised by the library's `CompilerWritten` entries (see [Code the library checked](#code-the-library-checked)), which its build writes for accessors the compiler wrote. `[CompilerGenerated]` is not used, since anyone can write it. Reading one also needs its getter's `Checked` entry, so a property of a library built before #250, or without the analyzers, is refused (`VER101`).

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
- **This analyzer reading an older library.** A library built before #250, or before the reviews of #254 (no `CheckedBuild` entry, or one of [another version](#same-verifiable-version) or format), has no `Checked` entries this analyzer believes, so no code of it is relied on: its calls, constructions, hand-written getters and static members are refused (`VER101`). Rebuild it with this version. Its contracts and markers are not used either.
- **A library built before checked-build format 26** records nothing about what its constructors leave unset, so it must be rebuilt: none of its record is believed. In this format each constructor has an `Unset` entry that lists the stored members it may leave at a `default` their type forbids, and `new` of the type elsewhere is `VER008` unless each one is set.
- **An older analyzer reading new metadata.** It does not know `Checked` entries and skips them, keeping its old behaviour.
- **`[UncheckedArithmetic]` code from a library built before the `Arithmetic` property existed.** The entry is ambiguous (that library may have been built with overflow checks on), so it fails closed: its precondition refuses calls with `VER006`, its postcondition is not assumed, and its type rule refuses constructions. Rebuild the library to use it.

## The metadata, in detail

You do not need this to use the feature. It helps when reading a library's attributes or an [export](../reference/cli.md#export).

- A precondition marker is a `Requires` entry whose expression is `false`, with the reason in a `NotExported` property.
- A type rule marker is an `IsValid` or `Invariant` entry keyed on the type (`T:...`) with `NotExported`. An older analyzer skips it.
- A property marker is a `Body` entry whose expression compiles nowhere, with `NotExported`. An older analyzer does not mistake the property for a stored field because of it.
- Constructions are `Construct` entries; `Equality`, `Copy` and `Deconstruct` are markers on the type.
- Code the library checked is a `Checked` entry with the expression `true`, keyed on the member (`M:...`), or on the type (`T:...`) for its static initialization.
- The build that checked it is a `CheckedBuild` entry keyed on the assembly's name, whose expression is the checked-build format and the Verifiable version, as `15;0.5.0` ([Same Verifiable version](#same-verifiable-version)). The format is raised whenever the rules for what a build checks change. A build that is not checked has a `CheckedBuild` entry whose expression is `withheld:<reason>` instead.

To read a project's contracts as JSON, use [`verifiable-query export`](../reference/cli.md#export).
