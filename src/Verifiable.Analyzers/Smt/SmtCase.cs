using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// One sealed record of a closed family, as a constructor of the family's datatype. Its parts are the fields of the
/// case itself, the base record's first.
/// </summary>
internal sealed record SmtCase(INamedTypeSymbol Symbol, string Constructor, string DowncastFunction);
