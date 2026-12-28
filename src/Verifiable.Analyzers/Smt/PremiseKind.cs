namespace Verifiable.Analyzers.Smt;

/// <summary>
/// Every kind of premise the prover sends to Z3 (#364): the closed list. The names are the labels the lowerer passes to <c>AddAssertion</c>
/// today (and so the text of <c>NamedPremise.Kind</c>, the CLI JSON and a golden file), so they never change without a decision on those.
/// <see cref="PremiseLedger"/> gives each one a justification.
/// </summary>
internal enum PremiseKind
{
    Requires,
    NonNullReference,
    NonDefault,
    ClosedEnum,
    TypeAlias,
    TypeInvariant,
    TypeRange,
    EnumRange,
    CollectionAxiom,
    SpanAxiom,
    StringAxiom,
    IndexRange,
    CalendarAxiom,
    DecimalRound,
    DecimalRounding,
    IntegerRounding,
    SsaBinding,
    HelperBody,
    CalleeEnsures,
    SameResult,
    FormatAxiom,
    LinqCountAxiom,
    SumUnfolding,
    SumCongruence,
    BitVecLink,
    FloatMathFact,
    SqrtFact,
    GenericClampFact,
    FloatRemainder,
    ParseAxiom,
    DecimalRange,
    GuidRange,
    NonNullCtor,
    TypeParameterValue,
    QueryAssumption,
}
