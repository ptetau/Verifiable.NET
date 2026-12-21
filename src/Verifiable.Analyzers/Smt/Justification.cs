namespace Verifiable.Analyzers.Smt;

/// <summary>
/// Why the prover may send a premise to Z3 (#364). Every <see cref="PremiseKind"/> has exactly one of these in <see cref="PremiseLedger"/>,
/// so a premise with no reason cannot be added.
/// </summary>
internal enum Justification
{
    /// <summary>A fact of the cage entry contract: assumed of a value that enters a member, and enforced for callers that are not proved (<c>VER008</c>, the run-time guard).</summary>
    EntryFact,

    /// <summary>A type rule that holds because the type is made only by checked code. No kind has this justification yet: the fact is an <see cref="EntryFact"/> kind today (S4 and S6 split it).</summary>
    Construction,

    /// <summary>True of every value of the type at run time (a range, a size limit). Backed by a translation-validation class (<see cref="PremiseRow.BackingTest"/>).</summary>
    TypeDomain,

    /// <summary>A .NET member or operator the prover models. Backed by a translation-validation class (<see cref="PremiseRow.BackingTest"/>).</summary>
    Modelled,

    /// <summary>What a callee guarantees: its proved <c>Spec.Ensures</c>, a constructor result that is not null, a type parameter's value.</summary>
    CalleeGuarantee,

    /// <summary>The meaning of a fresh symbol the prover introduced itself.</summary>
    Definition,

    /// <summary>A loop invariant. No kind has this justification: loop invariants reach Z3 through the path condition, not through <c>AddAssertion</c>.</summary>
    LoopInvariant,

    /// <summary>A premise of <c>verifiable-query</c> (<c>--assume</c>) only; it never occurs in a build.</summary>
    QueryOnly,
}
