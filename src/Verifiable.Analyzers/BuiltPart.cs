using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers;

/// <summary>
/// What a construction check reads of one stored part (#366): the facts it has at run time, and, the same, the goals
/// the prover asks where <see langword="new"/> calls the constructor. <see cref="Type"/> is the part's type, without
/// <c>Nullable</c>.
/// </summary>
internal sealed record BuiltPart(ISymbol Member, ITypeSymbol Declared, ITypeSymbol Type, bool NotNull, bool DeclaredEnum, bool InitializedArray, bool Rules)
{
    /// <summary>Whether the part may hold no value, so that its other facts hold only where it has one.</summary>
    public bool Optional => !NotNull && (Type.IsReferenceType || !SymbolEqualityComparer.Default.Equals(Type, Declared));
}
