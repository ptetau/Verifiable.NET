namespace Verifiable.Shared;

/// <summary>What the prover may rely on about a member's code, as a closed set (#363): every caller switches over it.</summary>
internal enum TrustClass
{
    /// <summary>This build checks it: in <c>[Verifiable]</c> scope with a body (not extern), or code the compiler wrote that runs none.</summary>
    ProvedHere,

    /// <summary>Another assembly records it as <c>Checked</c>, in a <c>CheckedBuild</c> of the current format.</summary>
    ProvedElsewhere,

    /// <summary><c>[PureAxiom]</c>: assumed by its author, not proved.</summary>
    Axiom,

    /// <summary>The prover knows its meaning: a listed .NET member, a generator's fixed template, a built-in operator.</summary>
    ModelledFramework,

    /// <summary>Everything else: unmarked, <c>[Unverifiable]</c>, <c>[Effects]</c>, <c>[VerifiableCandidate]</c>, extern, unlisted .NET members.</summary>
    Unproved,
}
