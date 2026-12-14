using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers;

/// <summary>
/// One part of a value: how it is reached, its type (and the type it is declared as, which decides whether a string is
/// assumed not null: <see cref="CageEntryContract.IsNonNull"/>), the end of its path (<c>.Lines</c>, <c>[i]</c>), whether it may
/// be null whatever its type says, and whether its member is <c>[NonDefault]</c>.
/// </summary>
internal sealed record ValuePart(
    ValuePartKind Kind,
    ITypeSymbol Type,
    ITypeSymbol Declared,
    string Suffix,
    bool AllowsNull = false,
    bool NonDefaultMember = false,
    int Index = 0,
    ISymbol? Member = null);
