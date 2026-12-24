using Microsoft.CodeAnalysis;

namespace Verifiable.Shared;

/// <summary>
/// "Is this .NET's own?" (#363), by the identity of its assembly, never by a name. It chooses a model (the manifest, or
/// the rules for the user's code) and says nothing of trust: that is <see cref="TrustClassifier"/>'s question. Its callers
/// are listed with a reason each in the architecture test <c>TrustClassifierTests</c>.
/// </summary>
internal static class DotNetIdentity
{
    /// <summary>Whether <paramref name="symbol"/> is declared in .NET.</summary>
    public static bool Declares(ISymbol symbol) => CheckedCodeRules.IsFramework(symbol);

    /// <summary>Whether <paramref name="member"/> is a member of a .NET type, read from metadata.</summary>
    public static bool DeclaresMember(ISymbol member)
    {
        var definition = member is IMethodSymbol { ReducedFrom: { } reduced } ? reduced : member.OriginalDefinition;
        return definition.DeclaringSyntaxReferences.IsDefaultOrEmpty &&
               definition.ContainingType is { } type && Declares(type);
    }
}
