namespace Verifiable.Analyzers.Subset;

/// <summary>What the table says about one construct. There is no default: a construct with no row is outside (#368).</summary>
internal enum SubsetClass
{
    /// <summary>In the subset, when its <see cref="SubsetCondition"/> holds.</summary>
    Supported,

    /// <summary>Outside the subset: <c>[Verifiable]</c> code gets the diagnostic the row names.</summary>
    Refused,

    /// <summary>Not made for C# source.</summary>
    NotCSharp,
}

/// <summary>What must hold for a supported construct. The list is closed: a new condition needs a member here.</summary>
internal enum SubsetCondition
{
    /// <summary>Nothing more.</summary>
    Always,

    /// <summary>The gatekeeper decides which forms of it are in (the member manifest, the declared types, mutability).</summary>
    Gatekeeper,

    /// <summary>A loop or a recursive method states <c>Spec.Decreases</c> (<c>SubsetWalk</c> asks for it).</summary>
    Measure,

    /// <summary>The compiler gives the expression a constant value (<c>SubsetWalk</c>).</summary>
    Constant,

    /// <summary>
    /// The prover refuses some shapes, positions or arguments that the table does not check yet (#368, S3 to S5). The
    /// <c>[Verifiable]</c> build reports them; nothing may call a method with one compatible.
    /// </summary>
    NotYetChecked,
}

/// <summary>One row of <see cref="SubsetTable"/>.</summary>
/// <param name="Class">Supported, refused or not C#.</param>
/// <param name="Condition">What must hold for a supported construct.</param>
/// <param name="Reason">Why it is refused, or refused when the condition does not hold.</param>
/// <param name="Instead">What to write instead.</param>
/// <param name="Id">
/// The diagnostic <c>[Verifiable]</c> code gets for it: VER001 to VER006 from the gatekeeper, VER101 from the prover.
/// <c>VerifiableSubsetAnalyzer</c> reports VER101 rows only, so nothing is reported twice.
/// </param>
internal sealed record SubsetRow(SubsetClass Class, SubsetCondition Condition, string Reason, string Instead, string Id);
