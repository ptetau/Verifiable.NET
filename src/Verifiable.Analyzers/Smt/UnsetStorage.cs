using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Shared;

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
        if (Unchecked(symbol, ctx, settings) is not { } type || symbol.Locations.FirstOrDefault(l => l.IsInSource) is not { } location)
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

    /// <summary>The type of a member of proved code that is left at a default nothing checked, or null.</summary>
    private static ITypeSymbol? Unchecked(ISymbol symbol, SymbolAnalysisContext ctx, CageEntrySettings settings)
    {
        if (StorageAnalysis.StoredType(symbol) is not { } type || !IsOfProvedCode(symbol, ctx.Compilation))
        {
            return null;
        }

        return StorageAnalysis.DefaultMayBreakAFact(symbol, type, settings) && IsNeverSet(symbol, ctx.CancellationToken) ? type : null;
    }

    private static bool IsOfProvedCode(ISymbol symbol, Compilation compilation)
    {
        if (symbol.IsImplicitlyDeclared || VerifiableSymbolHelpers.IsExemptGeneratedCode(symbol.ContainingType) ||
            VerifiableSymbolHelpers.HasAttribute(symbol, VerifiableSymbolHelpers.UnverifiableAttr) ||
            VerifiableSymbolHelpers.IsCandidate(symbol))
        {
            return false;
        }

        return VerifiableSymbolHelpers.HasAttribute(symbol, VerifiableSymbolHelpers.VerifiableAttr) ||
               TrustContext.ForBuild(compilation.Assembly, isRecorded: static (_, _) => false).Classify(symbol.ContainingType) == TrustClass.ProvedHere;
    }

    /// <summary>
    /// Whether nothing is certain to set the member. An object initializer may set a member that has a setter, so for a type
    /// whose only constructor is the compiler's, such a member is left to where the value is made.
    /// </summary>
    private static bool IsNeverSet(ISymbol symbol, CancellationToken cancellationToken)
    {
        if (symbol is IPropertySymbol { GetMethod: { } getter } && !StorageAnalysis.IsAutoGetter(getter))
        {
            return false;
        }

        return !(IsSettableOutside(symbol) && symbol.ContainingType.InstanceConstructors.All(c => c.IsImplicitlyDeclared)) &&
               !StorageAnalysis.IsAlwaysSet(symbol, cancellationToken);
    }

    private static bool IsSettableOutside(ISymbol symbol) => !symbol.IsStatic && symbol switch
    {
        IFieldSymbol field => !field.IsReadOnly,
        IPropertySymbol property => property.SetMethod is not null,
        _ => false,
    };
}
