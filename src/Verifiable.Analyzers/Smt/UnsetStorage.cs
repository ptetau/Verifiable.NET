using System;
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

        Refuse(ctx.ReportDiagnostic, location, $"{symbol.ContainingType.Name}.{symbol.Name}", type);
    }

    /// <summary>A constructor of a proved class answers for the members its bases leave to whoever makes the value.</summary>
    internal static void ReportInherited(SymbolAnalysisContext ctx, CageEntrySettings settings)
    {
        var type = (INamedTypeSymbol)ctx.Symbol;
        foreach (var constructor in type.InstanceConstructors.Where(c => !c.IsImplicitlyDeclared && !StorageAnalysis.IsCopyConstructor(c)))
        {
            for (var basis = type.BaseType; basis is not null; basis = basis.BaseType)
            {
                foreach (var member in basis.GetMembers().Where(m => IsLeftTo(constructor, m, ctx, settings)))
                {
                    Refuse(ctx.ReportDiagnostic, constructor.Locations.First(), $"{basis.Name}.{member.Name}", StorageAnalysis.StoredType(member)!);
                }
            }
        }
    }

    private static bool IsLeftTo(IMethodSymbol constructor, ISymbol member, SymbolAnalysisContext ctx, CageEntrySettings settings)
    {
        if (!IsProvedMakerOf(constructor, member, ctx.Compilation) || StorageAnalysis.StoredType(member) is not { } type ||
            !StorageAnalysis.DefaultMayBreakAFact(member, type, settings))
        {
            return false;
        }

        var owed = StorageAnalysis.IsRequired(member)
            ? StorageAnalysis.SetsRequiredMembers(constructor)
            : !StorageAnalysis.HasInitializer(member, ctx.CancellationToken);
        return owed && !ConstructorAssignment.Assigns(constructor, member, ctx.Compilation, ctx.CancellationToken);
    }

    private static bool IsProvedMakerOf(IMethodSymbol constructor, ISymbol member, Compilation compilation) =>
        !member.IsStatic && IsOwedBy(constructor, member) && IsOfProvedCode(constructor, compilation);

    /// <summary>A constructor that says it sets the required members answers for a base's, whatever the base declares.</summary>
    private static bool IsOwedBy(IMethodSymbol constructor, ISymbol member) =>
        IsLeftToTheMaker(member) || StorageAnalysis.IsRequired(member) && StorageAnalysis.SetsRequiredMembers(constructor);

    /// <summary>A member its declaration was not refused for, because whoever makes the value can set it.</summary>
    private static bool IsLeftToTheMaker(ISymbol member) =>
        IsSettableOutside(member) && member.ContainingType.InstanceConstructors.All(c => c.IsImplicitlyDeclared);

    private static (string Summary, string Fix) Explain(string type, StaticOrder.Found found) => found.How switch
    {
        StaticOrder.Kind.Read => (
            $"The initialization of '{type}' can read '{found.What}' before it is set, so it holds `default`, which nothing has checked.",
            $"Fix: Declare `{found.Unset}` above the code that can read it, in the same part of the type. In a static constructor, assign it in a statement of its own, not in a branch, before the read."),
        StaticOrder.Kind.CalledBack => (
            $"The initialization of '{type}' calls code that is not followed while '{found.Unset}' is unset, and '{found.What}', which that code can call back, reads it.",
            $"Fix: Declare this static after `{found.Unset}`; in a static constructor, assign `{found.Unset}` first."),
        StaticOrder.Kind.CalledBackWhileSet => (
            $"The initialization of '{type}' calls code that is not followed, and '{found.What}', which that code can call back, reads '{found.Unset}' while it is being set.",
            $"Fix: `{found.What}` reads `{found.Unset}` while it is being set; do not read it there."),
        _ => (
            $"The initialization of '{type}' runs '{found.What}', whose code cannot be followed, while '{found.Unset}' is unset.",
            $"Fix: Declare this static after `{found.Unset}`, or call a member that nothing can override, such as a static one or one of a sealed type."),
    };

    private static void Refuse(Action<Diagnostic> report, Location location, string name, ITypeSymbol type)
    {
        var shown = type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        var elm = ElmDiagnosticFormatter.Format(
            "STORAGE HOLDS AN UNCHECKED DEFAULT",
            location,
            $"Nothing sets `{name}` on every path, so it holds `default`, which was never checked as a `{shown}`: code that reads it assumes the facts of its type.",
            fixHint: "Fix: Initialize it (`= default` is proved like any value), assign it on every path of the constructor, or declare it nullable.",
            summary: $"'{name}' is left at `default`, which nothing has checked as a '{shown}': initialize it, assign it on every path of the constructor, or declare it nullable.");
        report(Diagnostic.Create(VerifiableDescriptors.InvalidContractExpression, location, elm));
    }

    /// <summary>The type of a member of proved code that is left at a default nothing checked, or null.</summary>
    private static ITypeSymbol? Unchecked(ISymbol symbol, SymbolAnalysisContext ctx, CageEntrySettings settings)
    {
        if (StorageAnalysis.StoredType(symbol) is not { } type || !IsOfProvedCode(symbol, ctx.Compilation))
        {
            return null;
        }

        return StorageAnalysis.DefaultMayBreakAFact(symbol, type, settings) && IsNeverSet(symbol, ctx.Compilation, ctx.CancellationToken) ? type : null;
    }

    private static bool IsOfProvedCode(ISymbol symbol, Compilation compilation)
    {
        if (symbol.IsImplicitlyDeclared || VerifiableSymbolHelpers.IsExemptGeneratedCode(symbol as INamedTypeSymbol ?? symbol.ContainingType) ||
            VerifiableSymbolHelpers.HasAttribute(symbol, VerifiableSymbolHelpers.UnverifiableAttr) ||
            VerifiableSymbolHelpers.IsCandidate(symbol))
        {
            return false;
        }

        return VerifiableSymbolHelpers.HasAttribute(symbol, VerifiableSymbolHelpers.VerifiableAttr) ||
               TrustContext.ForBuild(compilation.Assembly, isRecorded: static (_, _) => false).Classify(symbol as INamedTypeSymbol ?? symbol.ContainingType) == TrustClass.ProvedHere;
    }

    /// <summary>
    /// Whether nothing is certain to set the member. An object initializer may set a member that has a setter, so for a type
    /// whose only constructor is the compiler's, such a member is left to where the value is made.
    /// </summary>
    private static bool IsNeverSet(ISymbol symbol, Compilation compilation, CancellationToken cancellationToken)
    {
        if (symbol is IPropertySymbol { GetMethod: { } getter } && !StorageAnalysis.IsAutoGetter(getter))
        {
            return false;
        }

        return !IsLeftToTheMaker(symbol) &&
               !StorageAnalysis.IsAlwaysSet(symbol, compilation, cancellationToken);
    }

    /// <summary>A static that the type's own initialization can read before it is set (#366).</summary>
    internal static void ReportOrder(SymbolAnalysisContext ctx, CageEntrySettings settings)
    {
        var type = (INamedTypeSymbol)ctx.Symbol;
        if (!IsOfProvedCode(type, ctx.Compilation) ||
            StaticOrder.ReadBeforeSet(type, ctx.Compilation, settings, ctx.CancellationToken) is not { } read)
        {
            return;
        }

        var location = read.At.Syntax.GetLocation();
        var (summary, fix) = Explain(type.Name, read);
        var elm = ElmDiagnosticFormatter.Format("STATIC READ BEFORE IT IS SET", location, summary, fixHint: fix, summary: summary);
        ctx.ReportDiagnostic(Diagnostic.Create(VerifiableDescriptors.InvalidContractExpression, location, elm));
    }

    private static bool IsSettableOutside(ISymbol symbol) => !symbol.IsStatic && symbol switch
    {
        IFieldSymbol field => !field.IsReadOnly,
        IPropertySymbol property => property.SetMethod is not null,
        _ => false,
    };
}
