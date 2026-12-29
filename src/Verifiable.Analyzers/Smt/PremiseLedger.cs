using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// The ledger of premises (#364): one row for each <see cref="PremiseKind"/>, with the one <see cref="Justification"/> that lets the prover
/// send it to Z3. <c>CfgSsaLowerer.AddAssertion</c> refuses a kind that has no row (<c>VER101</c>), and
/// <c>CageEntryContract.AssumptionKinds</c> and <c>CageEntryContract.RuntimeCheckOf</c> are views of it.
/// <c>PremiseLedgerTests</c> keeps it closed: every kind the lowerer passes to <c>AddAssertion</c> has a row, and a row has a reason.
/// </summary>
internal static class PremiseLedger
{
    private const string TvProperties = "TranslationValidationProperties";
    private const string TvDecimal = "TranslationValidationDecimalProperties";
    private const string TvText = "TranslationValidationTextProperties";
    private const string TvCollection = "TranslationValidationCollectionProperties";
    private const string TvCalendar = "TranslationValidationCalendarProperties";
    private const string TvFloatMath = "TranslationValidationFloatMathProperties";

    /// <summary>The rows, in the order the old <c>CageEntryContract.AssumptionKinds</c> listed the kinds.</summary>
    internal static readonly ImmutableArray<PremiseRow> Rows =
    [
        // Facts of the cage entry contract: VER008 and the run-time guard enforce each of them.
        new(PremiseKind.Requires, Justification.EntryFact, "A Spec.Requires of the member: proved at proved call sites, checked by VER008 and by its own run-time call.",
            EntryFact: CageEntryFact.Requires, RuntimeCheck: RuntimeEntryCheck.SpecRequiresCall),
        new(PremiseKind.NonNullReference, Justification.EntryFact, "A reference that comes in is not null (a nullable-annotated one aside).",
            EntryFact: CageEntryFact.NonNull, RuntimeCheck: RuntimeEntryCheck.EntryGuard, MixedWith: Justification.Modelled),
        new(PremiseKind.NonDefault, Justification.EntryFact, "An ImmutableArray that is marked [NonDefault] is not the default value.",
            EntryFact: CageEntryFact.NonDefaultArray, RuntimeCheck: RuntimeEntryCheck.EntryGuard),
        new(PremiseKind.ClosedEnum, Justification.EntryFact, "An enum value is one of the declared members (VerifiableClosedEnums).",
            EntryFact: CageEntryFact.ClosedEnum, RuntimeCheck: RuntimeEntryCheck.EntryGuard),
        new(PremiseKind.TypeAlias, Justification.EntryFact, "The IsValid rule of a [TypeAlias] or [Refined] value.",
            EntryFact: CageEntryFact.TypeRule, RuntimeCheck: RuntimeEntryCheck.EntryGuard),
        new(PremiseKind.TypeInvariant, Justification.EntryFact, "An [Invariant] member of a value's type.",
            EntryFact: CageEntryFact.Invariant, RuntimeCheck: RuntimeEntryCheck.EntryGuard),

        // True of every value of the type at run time.
        new(PremiseKind.TypeRange, Justification.TypeDomain, "A value of a numeric type is within the range of the type.", BackingTest: TvProperties),
        new(PremiseKind.EnumRange, Justification.TypeDomain, "An enum value is within the range of its underlying type.", BackingTest: "TranslationValidationEnumProperties"),
        new(PremiseKind.CollectionAxiom, Justification.TypeDomain, "A collection's size is not negative and at most Array.MaxLength, and its default has no items (also the meaning of IndexOf and similar members).",
            BackingTest: TvCollection, MixedWith: Justification.Modelled),
        new(PremiseKind.SpanAxiom, Justification.TypeDomain, "A span or memory is never null and is at most Array.MaxLength long.", BackingTest: "TranslationValidationSpanProperties"),
        new(PremiseKind.StringAxiom, Justification.TypeDomain, "A string is at most the CLR's length limit (also the meaning of the string members the prover models).",
            BackingTest: TvText, MixedWith: Justification.Modelled),
        new(PremiseKind.IndexRange, Justification.TypeDomain, "System.Index and System.Range hold ints.", BackingTest: TvProperties),
        new(PremiseKind.CalendarAxiom, Justification.TypeDomain, "The Gregorian decomposition of a day number or a tick count, and the range of the parts of a DateTime.", BackingTest: TvCalendar),

        // The meaning of a .NET member or operator, and the definitions the prover writes its terms with.
        new(PremiseKind.DecimalRound, Justification.Modelled, "Round to even breaks a tie to the even neighbour.", BackingTest: TvDecimal),
        new(PremiseKind.DecimalRounding, Justification.Modelled, "How .NET rounds a decimal operation, or converts between decimal and a floating type.", BackingTest: TvDecimal),
        new(PremiseKind.IntegerRounding, Justification.Modelled, "How .NET converts a wide integer to a double.", BackingTest: "TranslationValidationWideNativeProperties"),
        new(PremiseKind.SsaBinding, Justification.Definition, "Names the value of an SSA variable: the symbol is fresh."),
        new(PremiseKind.HelperBody, Justification.Definition, "Defines the result of an inlined helper by its body: the symbol is fresh."),
        new(PremiseKind.CalleeEnsures, Justification.CalleeGuarantee, "The Spec.Ensures of a callee that is proved, assumed at its call site."),
        new(PremiseKind.SameResult, Justification.CalleeGuarantee, "A call of a proved method gives what the method gives for these arguments, each time: a method that could give another result is refused (SameResult)."),
        new(PremiseKind.FormatAxiom, Justification.Modelled, "The length of a formatted number or of ToString.", BackingTest: TvText),
        new(PremiseKind.LinqCountAxiom, Justification.Modelled, "Count against Any and All of an immutable collection.", BackingTest: TvCollection),
        new(PremiseKind.SumUnfolding, Justification.Modelled, "One step of the definition of Spec.Sum.", BackingTest: "TranslationValidationLoopProperties"),
        new(PremiseKind.SumCongruence, Justification.Modelled, "Spec.Sum over equal bounds is equal.", BackingTest: "TranslationValidationLoopProperties"),
        new(PremiseKind.BitVecLink, Justification.Modelled, "The int and the bit-vector view of a value agree where it is in range.", BackingTest: TvProperties),
        new(PremiseKind.FloatMathFact, Justification.Modelled, "The facts every math library agrees on (special values, ranges).", BackingTest: TvFloatMath),
        new(PremiseKind.SqrtFact, Justification.Modelled, "The facts of Math.Sqrt that IEEE 754 requires.", BackingTest: TvFloatMath),
        new(PremiseKind.GenericClampFact, Justification.Modelled, "The result of a generic clamp is one of its operands.", BackingTest: TvFloatMath),
        new(PremiseKind.FloatRemainder, Justification.Modelled, "The meaning of % on floating-point values.", BackingTest: "TranslationValidationFloatRemainder"),
        new(PremiseKind.ParseAxiom, Justification.Modelled, "What a Parse or TryParse of a number returns for an empty or a failing input.", BackingTest: TvText),
        new(PremiseKind.DecimalRange, Justification.Modelled, "A parsed decimal is within the range of decimal.", BackingTest: TvDecimal),
        new(PremiseKind.GuidRange, Justification.Modelled, "A parsed Guid is within 128 bits.", BackingTest: TvText),

        // What a callee or a constructor gives back.
        new(PremiseKind.NonNullCtor, Justification.CalleeGuarantee, "The result of new or with is not null."),
        new(PremiseKind.TypeParameterValue, Justification.CalleeGuarantee, "A value of a type parameter is null exactly when its type argument allows it."),

        // verifiable-query only: never made while a build lowers a member, and never allowed at entry.
        new(PremiseKind.QueryAssumption, Justification.QueryOnly, "The --assume of a verifiable-query question.", AllowedAtEntry: false),
    ];

    private static readonly ImmutableDictionary<string, PremiseRow> ByName =
        Rows.ToImmutableDictionary(r => r.Name, StringComparer.Ordinal);

    /// <summary>The row of <paramref name="kind"/>, or false for a label that is not a premise kind.</summary>
    internal static bool TryGet(string kind, out PremiseRow row) => ByName.TryGetValue(kind, out row!);

    /// <summary>The rows whose justification is <see cref="Justification.EntryFact"/>.</summary>
    internal static IEnumerable<PremiseRow> EntryFactRows => Rows.Where(r => r.Justification == Justification.EntryFact);
}
