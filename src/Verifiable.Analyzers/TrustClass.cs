namespace Verifiable.Shared;

/// <summary>What the prover may rely on about a member's code, as a closed set (#363): every caller switches over it.</summary>
internal enum TrustClass
{
    /// <summary>This build checks it: in <c>[Verifiable]</c> scope with a body.</summary>
    ProvedHere,

    /// <summary>Code the compiler wrote that runs none, outside <c>[Verifiable]</c> scope: relied on, though nothing proves it.</summary>
    CompilerWritten,

    /// <summary>Another assembly records it as <c>Checked</c>, in a <c>CheckedBuild</c> of the current format.</summary>
    ProvedElsewhere,

    /// <summary><c>[PureAxiom]</c>: assumed by its author, not proved.</summary>
    Axiom,

    /// <summary>The prover knows its meaning: a listed .NET member, a generator's fixed template, a built-in operator.</summary>
    ModelledFramework,

    /// <summary>Not trusted: a .NET member the manifest does not list.</summary>
    UnlistedDotNet,

    /// <summary>Not trusted: marked <c>[Verifiable]</c> in this assembly with no code to check (abstract, extern, a partial method with no implementation).</summary>
    NoBody,

    /// <summary>Not trusted: <c>[Verifiable]</c> in another assembly, with no <c>Checked</c> record.</summary>
    Unrecorded,

    /// <summary>Not trusted: everything else (unmarked, <c>[Unverifiable]</c>, <c>[Effects]</c>, <c>[VerifiableCandidate]</c>).</summary>
    Unproved,
}
