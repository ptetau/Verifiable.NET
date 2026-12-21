using System;
using Microsoft.CodeAnalysis;

namespace Verifiable.Shared;

/// <summary>
/// What <see cref="TrustClassifier"/> asks of its caller. The manifest and template layers stay behind these delegates, so
/// this file links into the generators, which cannot reference the analyzers.
/// </summary>
internal sealed class TrustContext
{
    public TrustContext(
        IAssemblySymbol assembly,
        Func<IAssemblySymbol, string, bool> isRecorded,
        Func<IMethodSymbol, bool> isModelled,
        Func<IMethodSymbol, bool> isUnprovedTemplate)
    {
        Assembly = assembly;
        IsRecorded = isRecorded;
        IsModelled = isModelled;
        IsUnprovedTemplate = isUnprovedTemplate;
    }

    /// <summary>The class of <paramref name="member"/> (<see cref="TrustClassifier.Classify"/>), so that a caller holding the context asks it directly.</summary>
    public TrustClass Classify(ISymbol member) => TrustClassifier.Classify(member, this);

    /// <summary>The assembly being built: its members are decided by scope, every other assembly's by what it records.</summary>
    public IAssemblySymbol Assembly { get; }

    /// <summary>Whether another assembly records the member ID as checked (<c>CheckContext.IsRecorded</c>).</summary>
    public Func<IAssemblySymbol, string, bool> IsRecorded { get; }

    /// <summary>Whether the prover models the member by its meaning: manifest-listed, the generator's fixed template, built-in.</summary>
    public Func<IMethodSymbol, bool> IsModelled { get; }

    /// <summary>Whether the member is template code of a constrained struct that the template does not vouch for.</summary>
    public Func<IMethodSymbol, bool> IsUnprovedTemplate { get; }
}
