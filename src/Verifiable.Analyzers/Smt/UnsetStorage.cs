using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Verifiable.Analyzers;

/// <summary>
/// A field or auto-property of proved code that nothing sets holds <see langword="default"/> (#428): proved code assumes of
/// what it reads the facts of its type, and no goal was ever set for a value no code wrote. Written as <c>= default</c>, the
/// same value is proved like any other, so it is refused until it is written.
/// </summary>
internal static class UnsetStorage
{
    internal static void Report(SymbolAnalysisContext ctx, CageEntrySettings settings)
    {
        var symbol = ctx.Symbol;
        if (symbol.IsImplicitlyDeclared || !VerifiableSymbolHelpers.IsProved(symbol) || VerifiableSymbolHelpers.IsExemptGeneratedCode(symbol.ContainingType) ||
            StorageAnalysis.StoredType(symbol) is not { } type ||
            (symbol is IPropertySymbol { GetMethod: { } getter } && !StorageAnalysis.IsAutoGetter(getter)) ||
            !DefaultMayBreakAFact(symbol, type, settings) ||
            StorageAnalysis.IsAlwaysSet(symbol, ctx.CancellationToken) ||
            symbol.Locations.FirstOrDefault(l => l.IsInSource) is not { } location)
        {
            return;
        }

        var name = $"{symbol.ContainingType.Name}.{symbol.Name}";
        var shown = type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        var elm = ElmDiagnosticFormatter.Format(
            "STORAGE HOLDS AN UNCHECKED DEFAULT",
            location,
            $"Nothing sets `{name}` on every path, so it holds `default`, which was never checked as a `{shown}`: code that reads it assumes the facts of its type.",
            fixHint: "Fix: Initialize it (`= default` is proved like any value), assign it on every path of the constructor, or declare it nullable.",
            summary: $"'{name}' is left at `default`, which nothing has checked as a '{shown}': initialize it, assign it on every path of the constructor, or declare it nullable.");
        ctx.ReportDiagnostic(Diagnostic.Create(VerifiableDescriptors.InvalidContractExpression, location, elm));
    }

    private static bool DefaultMayBreakAFact(ISymbol symbol, ITypeSymbol type, CageEntrySettings settings)
    {
        var declared = symbol switch
        {
            IFieldSymbol field => field.OriginalDefinition.Type,
            IPropertySymbol property => property.OriginalDefinition.Type,
            _ => type,
        };
        return CageEntryContract.IsNonNull(type, declared) ||
               VerifiableSymbolHelpers.IsNonDefaultMember(symbol, symbol.ContainingType, settings.NonDefaultArrays) ||
               CageEntryContract.IsNonDefaultable(type, settings);
    }
}
