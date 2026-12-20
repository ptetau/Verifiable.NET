# Which .NET (BCL) members the analyzer trusts, and where that is decided

Baseline for #131 (step A0). It lists every place that decides whether a framework member is trusted or modelled, and
what the code does today. The measured result for each public member is the snapshot
`tests/Verifiable.Analyzers.Tests/Bcl/bcl-trusted-today.txt`, kept up to date by `BclTrustedTodayTests` (see the end).
Line numbers are for the commit this was written on (main `f733eba`).

There is no single list. The decision is repeated in about a dozen places, by namespace, type, name or signature, and they
do not agree. That is what the manifest of A1 replaces.

## 1. The decision places

### Gatekeeper (VER006 and friends): may a verified method call this at all?

| Place | What it decides | How |
|---|---|---|
| `VerifiableGatekeeperAnalyzer.IsTrustedInvocation` (`VerifiableGatekeeperAnalyzer.cs:1268`) | Every call in `[Verifiable]` code is trusted or refused (VER006) | `string`: `StringIntrinsics.IsTrustedStringInvocation`. `Regex`: `IsSupportedRegexIsMatch` (1284). Else `IsTrustedPureMethod` |
| `IsSupportedRegexIsMatch` (`:1284`) | `Regex.IsMatch` | Name `IsMatch`; static `(string, string[, RegexOptions])`; instance `(string)` on a `[GeneratedRegex]` factory, property or a static readonly field |
| `VerifiableSymbolHelpers.IsTrustedPureMethod` (`VerifiableSymbolHelpers.cs:659`) | The main allow list for methods, operators and conversions | `[PureAxiom]`, `[Unverifiable]`, `[GeneratedRegex]`, `[Verifiable]` scope, constrained structs, builtin operators, then **by type and name** (below) |
| ... decimal and integers (`:726`) | `decimal`: `Abs Min Max Clamp Sign Round Truncate Floor Ceiling`, `Add Subtract Multiply Divide Remainder` (two decimals). `int/long/uint/ulong`: `Abs Min Max Clamp Sign` | `SpecialType` + name, any overload |
| ... `char` (`:732`) | `IsDigit IsLetter IsWhiteSpace` with one parameter | `SpecialType` + name + arity |
| ... `double`/`float` (`:733`) | `IsModeledFloatingPointStatic` (`:559`): `IsNaN IsInfinity ... Abs Min Max Clamp Sign Sqrt Truncate Floor Ceiling FusedMultiplyAdd`, `Round` with one parameter. Instance `Equals`/`CompareTo(self)` (`:742`) | name |
| ... `System.Collections.Immutable` (`:748`) | By type then name: `ImmutableArray/List.Create`; `ImmutableArray<T>`, `ImmutableList<T>`, `IImmutableList<T>`: `Add SetItem RemoveAt Insert get_Length get_Count get_IsEmpty get_IsDefault get_IsDefaultOrEmpty get_Item GetEnumerator`; the enumerators `MoveNext get_Current`; dictionary and set members | type display string + name |
| ... `System.Math` / `MathF` (`:772`) | `Abs Min Max Clamp Sign DivRem Round Truncate Floor Ceiling Sqrt FusedMultiplyAdd` (MathF without `DivRem`) | type + name, any overload |
| ... `Enumerable`, `ImmutableArrayExtensions` (`:783`) | `Any All Count Where Select GroupBy` | type + name, any overload |
| ... `Guid` (`:788`) | `Equals` | type + name |
| ... `ValueTuple`, `KeyValuePair`, `IComparable<T>`, `IEquatable<T>`, any tuple or enum type (`:794-803`) | **every** member | type only |
| ... user-defined operators and conversions (`:702`) | Trusted when compiler-written or declared by a framework namespace (`System.*`, `Microsoft.*`) | namespace |
| `StringIntrinsics.IsTrustedStringMethod` (`StringIntrinsics.cs:31`) | `string.IsNullOrEmpty`, `IsNullOrWhiteSpace`, `Join` (`IsSupportedJoinOverload`), `Trim()`, `Contains`/`StartsWith`/`EndsWith` (`IsSupportedSearchOverload`), `char.ToString` | name + signature; `IsTrustedStringInvocation` (`:66`) also needs a constant `StringComparison.Ordinal` |
| `CalendarArithmetic.IsTrustedCalendarMethod` (`Smt/CalendarArithmetic.cs:91`) | `DateOnly`, `DateTime`, `DateTimeOffset`, `TimeSpan` (`Classify`, `:48`): `Add*`, `Subtract`, `Compare*`, `Equals`, `FromTicks/Days/...`, `Negate`, `Duration`, `ToUnixTime*` | type kind + name (never a nondeterministic member) |
| `IsTrustedPropertyGetter` (`VerifiableSymbolHelpers.cs:874`) | Every property read | `string.Length/Empty/Chars`; **every** property of `Nullable<T>`, `IReadOnlyList/Collection<T>`, `IGrouping`, `DateOnly`, `DateTime`, `DateTimeOffset`, `TimeSpan`; immutable `Empty Length Count IsEmpty IsDefault IsDefaultOrEmpty Item`; or a trusted getter |
| `IsModelledFrameworkConstruction` (`:573`) | `new T(...)` of a framework type (VER006 at `VerifiableGatekeeperAnalyzer.cs:587`) | struct `new S()`, `new T?(v)`, tuples (`IsModelledTupleConstructor`, `:609`), `KeyValuePair(k, v)`, calendar constructors (`IsModelledCalendarConstructor`, `:621`: `DateOnly(int,int,int)`, `DateTime(long)/(3 ints)/(6 ints)`, `TimeSpan(long)/(3 ints)/(4 ints)`) |
| `IsNondeterministicMember` (`:825`), `IsMutableCollectionType` (`:387`), `IsSharedStateType` (`:443`), `IsNondeterministicType` (`:945`), `IsReflectionSymbol` (`:955`) | Refusals (VER002, VER004, VER006) by type or member name: `DateTime.Now`, `Guid.NewGuid`, `Random`, `System.IO.*`, mutable static fields... | namespace, type, name |
| Operators and conversions (`ReportUntrustedOperator`, `VerifiableGatekeeperAnalyzer.cs:1099`) | A user-defined operator or conversion is a call: needs `IsTrustedPureMethod` | method |
| Interpolated strings (`VerifiableGatekeeperAnalyzer.cs:1165`) | The `ToString` of each formatted hole | `FindToString`, then `IsTrustedPureMethod` |
| `StaticInitialization.IsPlain` (`StaticInitialization.cs:63`) | What a static initializer may do without VER-level unchecked code | framework statics and readonly fields; a framework `new`; calls via `IsTrustedInvocation`; properties via `IsTrustedPropertyGetter` |

### Lowerer (`CfgSsaLowerer`): does the prover model it (else VER101)?

`LowerInvocation` (`Smt/CfgSsaLowerer.cs:3669`) dispatches in this order. Each step is its own name test.

| Step | Line | What |
|---|---|---|
| `Spec.*` | 3680 | `Result`, `Implies`, `ForAll`, `Exists`, `Sum`; other `Spec` calls are annotations |
| record `<Clone>$` | 3722 | `with` |
| `TryLowerRegexIsMatch` | 3733 (def. 5679) | `Regex.IsMatch` |
| `TryLowerLinqInvocation` | 3739 (`ImmutableQueries.cs:37`) | LINQ over immutable sequences |
| `TryLowerStringIntrinsic` | 3745 (`Strings.cs:121`) | `StringIntrinsics.Classify` |
| `ImmutableList/Array.Create` | 3755 | literal items only |
| comparer parameter refusal | 3800 | `IEqualityComparer<T>`, `IComparer<T>` |
| `Nullable<T>.GetValueOrDefault()`, `get_HasValue` | 3806, 3815 | by name |
| `[TypeAlias]/[Refined]` `From`, `IsValid` | 3833 | |
| `Result<T,E>.Ok/Fail` | 3877 | |
| `GetValueOrDefault(dict, key)` extension | 3895 | **by name only**, then the first argument must be a modelled dictionary |
| `ImmutableDictionary` members | 3915 | `ContainsKey GetValueOrDefault Add SetItem Remove`, `Count` |
| `ImmutableList/Array` members | 3970 | `Add SetItem RemoveAt Insert`, `Count/Length/...` through the translator |
| `ImmutableHashSet` members | 4050 | `Contains Add Remove` |
| static `ImmutableDictionary/HashSet.Create()` | 4077 | |
| `TryLowerFloatIntrinsic` | 4087 (`Floats.cs:659`) | `double`/`float`/`Math`/`MathF` by name (`IsModeledFloatingPointStatic` for the gatekeeper) |
| `TryLowerDecimalRounding` | 4092 (`Calendar.cs:15`) | `Math.Round`/`decimal.Round` of a decimal (digits constant) |
| `TryLowerCalendarInvocation` | 4097 (`Calendar.cs:375`) | calendar methods; `TryLowerCalendarStaticMember` (`:199`) for static members, `TryLowerCalendarObjectCreation` (`:239`) for constructors, `TryLowerCalendarBinaryOperator` (`:616`) for `+ -` |
| `TryLowerDivRem` | 4105 (`Division.cs:154`) | `Math.DivRem`, `int/long.DivRem` (two-argument form) |
| `decimal.Add/...` | 4115 | to the operator |
| `TryLowerMathWidthIntrinsic`, `Abs`, `Max`, `Min` | 4126 (`Widths.cs:771`) | `Math` and `decimal/int/long/uint/ulong` by name |
| `Equals` of a type with no source | 4172 | any framework `Equals(x)`: structural equality, or VER101 for reference types |
| virtual calls | 4198 | needs an exact receiver type |
| `LowerHelperCall` | 4246 | everything else. Since #168 an unmodelled framework member throws (VER101) unless `TotalUnmodelledFrameworkMembers` lists it (`VerifiableSymbolHelpers.cs:640`: `object..ctor`, `char.IsDigit/IsLetter/IsWhiteSpace(char)`), in which case the result is a fresh value of its type (**opaque**) |

Other lowerer decisions: `LowerPropertyReference` (`:2804`; then `ResolveMemberAccess`, `:3085`, which falls to
`ContractExpressionTranslator.TryTranslateMemberOnReceiver`, `ContractExpressionTranslator.cs:25`: `string.Length`,
dictionary/set `Count`, sequence `Count Length IsDefault IsDefaultOrEmpty IsEmpty`, `Nullable.HasValue/Value`, calendar members,
composite fields; a static property that nothing models is opaque `sprop`/`prop`), `LowerFieldReference` (`:3027`, calendar
statics, immutable `Empty`, `Guid.Empty`, constants; any other framework static field is opaque `fld`),
`LowerObjectCreation` (`:3358`: calendar constructors, then `IsModelledFrameworkConstruction`, `new T?(v)`, composites),
`TryLowerUserOperator`/`TryLowerUserEquality` (`Equality.cs:187`, `:27`, via `IsTrustedPureMethod`), conversions (`TryLowerFloatDecimalConversion`,
`TryLowerIntegralOrEnumConversion`), enumerator calls for `foreach` (`Loops.cs:388-442`).

### Other deciders

| Place | What it decides |
|---|---|
| `VerifiableSmtAnalyzer.HasKnownObligationSource` (`Smt/VerifiableSmtAnalyzer.cs:914`) | Removed in #250: an untranslatable method is now always an error. It decided only whether one was an error or a warning, from a list of `Enumerable`, `ImmutableDictionary.Add`, `ImmutableArray` `Add/SetItem/RemoveAt/Insert`, `Regex.IsMatch`, string `Trim/Contains/StartsWith/EndsWith`, calendar methods and operators |
| `ContractMetadataGenerator.IsPureCallee` (`Verifiable.Generators/ContractMetadataGenerator.Construction.cs:549`) | Whether a constructor may call a method and still be projected: **all** of `string`, `decimal`, `int`, `long`, `uint`, `ulong`, `Math`, `Enumerable`, `ImmutableArrayExtensions`, `DateOnly`, `DateTime`, `DateTimeOffset`, `TimeSpan`, `Spec`, and the whole `System.Collections.Immutable` namespace |
| `IsFrameworkNamespace` (`VerifiableSymbolHelpers.cs:812`) | `System.*` / `Microsoft.*` decides the "framework" rules above |

## 2. What the snapshot shows (3321 public members probed)

Each member gets one probe call; columns are the gatekeeper, the lowerer (with symbolic arguments, and with literals where that
differs), and the generator's `IsPureCallee`. Counts by area (a member is "modelled" if the lowerer models it with either kind of argument):

| Area | members | gatekeeper accepts | lowerer models | both | lowerer opaque | lowerer refuses | unprobed |
|---|---:|---:|---:|---:|---:|---:|---:|
| CollectionExtensions | 10 | 0 | 0 | 0 | 0 | 10 | 0 |
| Enum | 47 | 0 | 0 | 0 | 0 | 47 | 0 |
| Guid | 51 | 10 | 9 | 9 | 0 | 42 | 0 |
| Half | 194 | 13 | 60 | 13 | 0 | 134 | 0 |
| IComparable/IEquatable | 3 | 2 | 1 | 1 | 0 | 2 | 0 |
| IEnumerable/IEnumerator | 2 | 0 | 0 | 0 | 1 | 1 | 0 |
| IReadOnlyList/Collection | 2 | 2 | 0 | 0 | 1 | 1 | 0 |
| Immutable (all types of the namespace) | 665 | 93 | 44 | 42 | 42 | 578 | 1 |
| KeyValuePair | 7 | 7 | 2 | 2 | 2 | 3 | 0 |
| Linq: Enumerable | 228 | 17 | 7 | 7 | 0 | 221 | 0 |
| Linq: IGrouping | 1 | 1 | 0 | 0 | 1 | 0 | 0 |
| Linq: ImmutableArrayExtensions | 36 | 6 | 5 | 5 | 0 | 31 | 0 |
| Math | 120 | 73 | 74 | 66 | 0 | 46 | 0 |
| MathF | 44 | 13 | 10 | 10 | 0 | 34 | 0 |
| Nullable | 15 | 6 | 7 | 6 | 0 | 8 | 0 |
| Regex | 77 | 3 | 2 | 1 | 4 | 71 | 0 |
| ValueTuple | 42 | 42 | 17 | 17 | 0 | 25 | 0 |
| bool | 16 | 3 | 2 | 1 | 2 | 12 | 0 |
| calendar (DateOnly, TimeOnly, DateTime, DateTimeOffset, TimeSpan) | 453 | 185 | 136 | 135 | 12 | 305 | 0 |
| char | 65 | 5 | 3 | 2 | 3 | 59 | 0 |
| decimal | 126 | 55 | 54 | 53 | 0 | 72 | 0 |
| double | 129 | 28 | 28 | 28 | 0 | 101 | 0 |
| float | 129 | 28 | 28 | 28 | 0 | 101 | 0 |
| integers (Byte ... UInt128) | 666 | 59 | 181 | 59 | 8 | 477 | 0 |
| object / ValueType | 10 | 1 | 0 | 0 | 0 | 10 | 0 |
| string | 183 | 23 | 16 | 15 | 1 | 161 | 5 |
| **all** | 3321 | 675 | 686 | 500 | 77 | 2552 | 6 |

(The 6 unprobed members have a pointer in their signature, or `ImmutableArray<T>.CastUp`, which needs a reference type
argument related to another.)

### Mismatches (gatekeeper and lowerer disagree)

1. **Gatekeeper accepts, lowerer refuses (VER101 after the gatekeeper passed): 175 members.** The user sees a VER101 for code
   the gatekeeper called trusted. The groups:
   - calendar properties (`DateOnly/DateTime/DateTimeOffset.Year`, `Month`, `Day`, `Hour`..., `DayOfYear`, `Kind`, `TimeOfDay`,
     `TimeSpan.TotalMicroseconds`...) and `DateTime.Add*(double)`, `TimeSpan.From*(double)` with a non-constant argument:
     `IsTrustedPropertyGetter` trusts every property of the four calendar types, the lowerer models only some (the double forms only
     for a constant argument);
   - `Math.Round(double, int)`, `Round(double, MidpointRounding)`, all `decimal.Round`/`Math.Round(decimal, ...)` forms but
     `Round(decimal)` and the constant-digits one, `MathF.Round` with digits, `Math.DivRem(a, b, out r)`: trusted by name, any overload;
   - `string.StartsWith(string)`, `string.EndsWith(string)` (culture-sensitive; the lowerer models the ordinal forms only) and
     `string.Join` with an array, span or `IEnumerable` (only written-out items are modelled);
   - `ValueTuple`: `Create`, `Equals(object)`, `GetHashCode`, `ToString`, `CompareTo` (everything on `ValueTuple` is trusted by type);
     `KeyValuePair.Create/Deconstruct/ToString`; `ValueType.Equals(object)` (since B3: the lowerer models it for a struct of
     the program whose structural verdict allows it, called with a value of that struct; the probe passes an `object`); `Guid.Equals(object)`, `DateTime.Equals(object)`, `CompareTo(object)`, `IComparable<T>.CompareTo`;
   - immutable collections: the `IImmutableList/Dictionary/Set` interface members (trusted by name; the lowerer wants the concrete
     type), `ImmutableArray.Create` of an array or span, `GetEnumerator`/`MoveNext` called directly (`foreach` goes another way),
     `op_Equality`/`op_Inequality`, `ImmutableDictionary/HashSet.IsEmpty`;
   - LINQ: `Select` and `Where` with an index parameter, all `GroupBy` overloads except the modelled shapes, `ImmutableArray.Builder.Any`.
2. **Gatekeeper accepts, lowerer accepts but the result is opaque (fresh unconstrained value): 27 members.**
   `char.IsDigit/IsLetter/IsWhiteSpace(char)` (deliberate, #168), the static fields `string.Empty`, `bool.TrueString`, `bool.FalseString`,
   `Regex.InfiniteMatchTimeout` (`string.Empty` is not known to be `""`: the lowerer special-cases the *property* case only;
   imprecise, not unsound), `KeyValuePair`/`IReadOnlyList.Item`/`IGrouping` properties, immutable enumerator properties and `Builder` properties.
3. **Gatekeeper refuses, lowerer models: 185 members.** Harmless (the gatekeeper stops them first) but it shows the lowerer
   handles more than is reachable: `Int128`/`UInt128`/`Half` conversions and operators (about 110), `Math.Min/Max/Clamp(nint/nuint)`,
   `Int32/64.Equals`, `string.Equals(string)`, `TimeOnly` properties, `Regex.Options/RightToLeft/MatchTimeout`.
4. **Generator versus gatekeeper.** `IsPureCallee` trusts whole types and a whole namespace. Of the 2682 methods it was asked about,
   it calls 1384 pure that the gatekeeper refuses (the `System.Collections.Immutable` namespace about 530, all of `Enumerable` 211,
   `int/long/uint/ulong` about 180, `string` 150, the calendar types 170, `decimal` 61, `Math` 47), and calls 97 impure that
   the gatekeeper accepts (`ValueTuple`, `KeyValuePair`, `char.IsDigit`, `Guid.Equals`, `Regex.IsMatch`, `MathF`...). A constructor may
   call, for example, `string.Format` or `int.Parse` and still be projected by the generator, while the same call in a method is refused (VER006).
5. **By-type trust that is wider than the model.** `IsTrustedPureMethod` trusts every member of `ValueTuple`, `KeyValuePair`,
   `IComparable<T>`, `IEquatable<T>` and every enum and tuple type; `IsTrustedPropertyGetter` every property of `Nullable<T>`, `IReadOnlyList<T>`, `IGrouping` and the four calendar types.
   Together with `IsPureCallee` these are the places where an unmodelled member is silently trusted; the lowerer is the only backstop.

Not probed (the probe cannot tell): whether a modelled member is modelled *correctly* (the translation-validation tests, C1/C2/C4, do that); specification
context (`Spec.Requires/Ensures` bodies, where `LowerHelperCall` is not allowed to return a fresh value and the answer can differ); a member whose
model needs a particular argument shape (the probe passes parameters, plus a second run with literals).

## 3. The snapshot test

`tests/Verifiable.Analyzers.Tests/Bcl/BclTrustedTodayTests.cs` (with `BclMemberProbe.cs`) does the following. It takes about 12 to 16 seconds and uses no solver.

1. It lists the public members of the types above from the .NET reference assemblies the test project compiles against
   (`bcl-reference-assemblies.txt`, written by the `WriteBclReferenceAssemblies` target of the test project), so the list does not
   depend on the runtime that runs the test.
2. For each member it compiles one tiny `[Verifiable]` method that calls it (type arguments are chosen by trial to meet
   constraints; lambdas are passed in place; `StringComparison` is `Ordinal`).
3. The gatekeeper analyzer runs over the compilation (`accepted` or `refused:VERxxx`). The lowerer lowers each method
   directly, with no solver (`modelled`; `refused` for a lowering error, VER101; `opaque` when the result is a fresh free symbol
   named `call_*`, `prop*`, `sprop`, `virt_*`, `fld` or `bin`), and the generator's `IsPureCallee` is asked about the call.
4. The result is compared with the sorted snapshot `bcl-trusted-today.txt` (documentation ID, gatekeeper, lowerer, lowerer with literal arguments, generator).
   The test fails when they differ, and says how to regenerate:

   `VERIFIABLE_UPDATE_SNAPSHOTS=1 dotnet test tests/Verifiable.Analyzers.Tests -c Release --filter FullyQualifiedName~BclTrustedTodayTests`

   so a change to any decision helper shows up in review as a change to the snapshot.

## 4. The manifest (step A1)

`src/Verifiable.Analyzers/Bcl/BclManifest.cs` (types and the key helper `BclManifest.KeyOf`) and `BclManifest.Data.cs` (the table, grouped
by area) hold one entry per member the gatekeeper accepts and the lowerer models or keeps opaque: 527 entries (500 modelled, 27 opaque).
Each has the documentation ID, the lowering that handles it (`BclModel`, grouped by the `TryLowerX` method), `Use`, the arguments
it needs (`ArgumentGate`) and what it can throw. A throw has the CLR exception, the obligation the lowerer emits for it (`None` where it
emits nothing: a soundness gap) and a witness that throws on .NET 8 to 11. Nothing reads the manifest yet except
`BclManifestTests`, which checks it against the reference assemblies, the snapshot above, the runtime (every witness throws) and the
analyzer (every witness is rejected, except those marked `None`). The file is also linked into `Verifiable.Generators`.

Every modelled entry also has a deterministic edge sweep (#335, `BclEdgeSweep.cs`, `BclEdgeSweepRunner.cs`, `BclEdgeSweepTests.cs`). The random
translation-validation tests sample the input space; the sweep does not. For each entry it reads the member's signature, takes the extreme values
of each parameter's type (`int.MinValue`, `int.MinValue + 1`, `-1`, `0`, `1`, `int.MaxValue - 1`, `int.MaxValue` and the other widths' edges; `null`,
`default`, `NaN`, `±Inf`, `-0.0`), makes the whole cross product when it has at most 64 calls (else a cover of it: every value of every parameter,
and the corners), runs each call on the CLR and checks that the analyzer admits the CLR's result (`r != clr` is refuted), that it proves it where
it can pin it, and that it refutes an obligation exactly where the CLR threw. An entry whose call the prover accepts in one written shape
(`ShapeOnly`) has that shape written by hand in `BclEdgeSweep.Hand.cs`. `BclManifestTests.EveryModelledEntry_HasAnEdgeSweep` fails if a modelled
entry has no sweep, or a sweep that leaves a value of a parameter out.

Three holes the manifest's witnesses showed were closed in the same PR: `TimeSpan * double`, `double * TimeSpan` and `TimeSpan / double` now
carry the NaN and overflow obligations; a method call on a collection that may be null (`ImmutableList<int>? l`) now needs a non-null
receiver, whichever collection branch handles it; and `DateTimeOffset o = dateTime` is refused (VER101), since its offset and its throw
depend on the local time zone. A collection whose type is not annotated `?` is still trusted to be non-null, as for every other reference type.

## 5. The gatekeeper reads the manifest (step A3)

Every decision of section 1 outside the lowerer now asks `src/Verifiable.Analyzers/Bcl/BclTrust.cs`, which is linked into
`Verifiable.Generators` like the manifest: `IsTrustedPureMethod`, `IsTrustedPropertyGetter`, `IsModelledFrameworkConstruction`,
`StringIntrinsics.IsTrustedStringMethod`/`IsTrustedStringInvocation`, `CalendarArithmetic.IsTrustedCalendarMethod`, the regex check
(`IsSupportedRegexIsMatch` is gone), framework field reads (new: constants and tuple element fields stay structural), `StaticInitialization.IsPlain`
(plus `new Regex(constant)` for a static regex field, which the regex model reads), `HasKnownObligationSource` (a framework member the manifest
says can throw, or does not list; removed in #250) and the generator's `IsPureCallee` (an entry whose `Use` is `Both`). A member is trusted when the
manifest lists it, its `Use` allows the context (`IsSpecificationUse` decides code or specification) and its argument gate holds at the
call (`BclTrust.GateHolds`; a gate it does not know fails). The rules by namespace and type (framework operators and conversions;
`ValueTuple`, `KeyValuePair`, `IComparable<T>`, `IEquatable<T>`, tuples and enums; every property of the calendar types, `Nullable<T>`,
`IReadOnlyList<T>`, `IGrouping`) are deleted. The snapshot's gatekeeper column now says `/literals:accepted` for a member accepted only
with constant arguments; `BclTrustTests` checks the agreement in code (the snapshot) and in specifications (a second probe run), and the
entries the probe cannot call in their gated shape (`BclManifestTests.ShapeOnly`) with a program each.
