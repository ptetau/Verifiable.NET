namespace Verifiable.Analyzers.Smt;

/// <summary>One row of <see cref="PremiseLedger"/>: why one kind of premise may be sent to Z3 (#364).</summary>
/// <param name="Kind">The kind. Its name is the label the lowerer gives the assertion, and the text <c>NamedPremise.Kind</c> and the CLI JSON show.</param>
/// <param name="Justification">The one reason it may be assumed.</param>
/// <param name="Reason">A sentence that says why.</param>
/// <param name="AllowedAtEntry">Whether the prover may make it while it assumes facts of a value that comes into a member (the old <c>CageEntryContract.AssumptionKinds</c>).</param>
/// <param name="EntryFact">For an entry fact, the <see cref="CageEntryFact"/> that <c>VER008</c> enforces; null for every other row.</param>
/// <param name="RuntimeCheck">For an entry fact, how the run-time half checks it; null for every other row.</param>
/// <param name="BackingTest">For <see cref="Justification.TypeDomain"/> and <see cref="Justification.Modelled"/>: the name of the translation-validation test class that backs it (owner decision Q2 of #364). The class must exist and must go red when the fact is flipped; S5 builds that matrix.</param>
/// <param name="MixedWith">A second justification that some sites of this kind have. S4b splits such a kind; null when the kind is pure.</param>
internal sealed record PremiseRow(
    PremiseKind Kind,
    Justification Justification,
    string Reason,
    bool AllowedAtEntry = true,
    CageEntryFact? EntryFact = null,
    RuntimeEntryCheck? RuntimeCheck = null,
    string? BackingTest = null,
    Justification? MixedWith = null)
{
    /// <summary>The kind as the text the lowerer uses.</summary>
    internal string Name => Kind.ToString();
}
