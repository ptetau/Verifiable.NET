using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers;

/// <summary>
/// <see langword="new"/> of a type that is, or derives from, a type of another assembly (#366): refused unless every member whose
/// default breaks its type is known to be set (<see cref="ConstructionSets"/>). In checked code in every build; in other
/// code under the boundary opt-in.
/// </summary>
internal static class LibraryUnsetMembers
{
    internal static void Register(CompilationStartAnalysisContext context, bool enforced) =>
        context.RegisterOperationAction(ctx => Analyze(ctx, enforced), OperationKind.ObjectCreation);

    private static void Analyze(OperationAnalysisContext ctx, bool enforced)
    {
        var creation = (IObjectCreationOperation)ctx.Operation;
        if (creation is not { Type: INamedTypeSymbol type, Constructor: { } constructor } || creation.Parent is IAttributeOperation || !IsOfAnotherAssembly(type, ctx.Compilation) ||
            !IsJudged(ctx.ContainingSymbol, type, enforced) || Reason(ctx, creation, type, constructor) is not { } reason)
        {
            return;
        }

        var declared = VerifiableSymbolHelpers.DeclarationIn(type, ctx.Compilation);
        ctx.ReportDiagnostic(VerifiableDescriptors.CreateScopedWithContext(
            VerifiableDescriptors.UncheckedBoundaryCall,
            creation.Syntax.GetLocation(),
            isCandidate: false,
            ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER008_DefaultValue"),
            declared,
            declared is not null ? $"`{type.Name}` is declared here:" : null,
            type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
            reason));
    }

    private static bool IsOfAnotherAssembly(INamedTypeSymbol type, Compilation compilation)
    {
        // An alias has its own rules (AliasDefaults).
        if (VerifiableSymbolHelpers.IsConstrainedStruct(type))
        {
            return false;
        }

        for (var current = type; current is not null; current = current.BaseType)
        {
            if (!ConstructionSets.IsTrusted(current, compilation) && !SymbolEqualityComparer.Default.Equals(current.ContainingAssembly, compilation.Assembly))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsJudged(ISymbol owner, INamedTypeSymbol type, bool enforced)
    {
        if (VerifiableSymbolHelpers.IsExemptGeneratedCode(owner) || VerifiableSymbolHelpers.IsEntryGuardCode(owner))
        {
            return false;
        }

        // Unproved code: a type whose values are walked where they cross needs no rule here.
        return !InboundBoundaryAnalyzer.IsUncheckedCaller(owner) || enforced && CageEntryContract.IsMadeByCheckedCode(type);
    }

    private static string? Reason(OperationAnalysisContext ctx, IObjectCreationOperation creation, INamedTypeSymbol type, IMethodSymbol constructor)
    {
        if (ConstructionSets.LeftBy(constructor, ctx.Compilation, own: false, ctx.CancellationToken) is not { } left)
        {
            return "a value whose library does not record what its constructor leaves unset (rebuild it with this version)";
        }

        var set = (creation.Initializer?.Initializers.OfType<ISimpleAssignmentOperation>() ?? [])
            .Select(a => a.Target).OfType<IMemberReferenceOperation>().Select(m => ConstructionSets.Id(m.Member))
            .ToImmutableHashSet(StringComparer.Ordinal);
        var settings = CageEntryContract.SettingsFor(ctx.Options, creation.Syntax.SyntaxTree);
        var members = ConstructionSets.Members(type).ToList();
        foreach (var id in left.Except(set).OrderBy(i => i, StringComparer.Ordinal))
        {
            var member = members.Find(m => string.Equals(ConstructionSets.Id(m), id, StringComparison.Ordinal));
            var stored = member switch { IFieldSymbol field => field.Type, IPropertySymbol property => property.Type, _ => null };
            if (member is null || stored is null || StorageAnalysis.DefaultMayBreakAFact(member, stored, settings))
            {
                return $"a value with `new` that leaves `{id.Substring(id.LastIndexOf('.') + 1)}` unset (it starts as `default`)";
            }
        }

        return null;
    }
}
