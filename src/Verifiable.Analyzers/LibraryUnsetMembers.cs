using System;
using System.Collections.Immutable;
using System.Globalization;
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
        // No proof reads what an attribute holds.
        if (creation.Parent is IAttributeOperation)
        {
            return;
        }

        if (creation is not { Type: INamedTypeSymbol type, Constructor: { } constructor } || !IsOfAnotherAssembly(type, ctx.Compilation) ||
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
        foreach (var item in left.OrderBy(i => i, StringComparer.Ordinal))
        {
            var id = ConstructionSets.IdOf(item);
            var member = members.Find(m => string.Equals(ConstructionSets.Id(m), id, StringComparison.Ordinal));
            if (!set.Contains(id) && MayBreak(member, item.Substring(id.Length).TrimStart('|'), type, settings))
            {
                var who = IsSettable(member, ctx.Compilation) ? string.Empty : "; only the library can set it";
                return $"a value with `new` that leaves `{id.Substring(id.LastIndexOf('.') + 1)}` unset (it starts as `default`{who})";
            }
        }

        return null;
    }

    /// <summary>A member seen here is judged by its type; one only the library sees, by the condition it recorded.</summary>
    private static bool MayBreak(ISymbol? member, string condition, INamedTypeSymbol type, CageEntrySettings settings)
    {
        if ((member switch { IFieldSymbol field => field.Type, IPropertySymbol property => property.Type, _ => null }) is { } stored)
        {
            return StorageAnalysis.DefaultMayBreakAFact(member!, stored, settings);
        }

        if (condition.StartsWith("p:", StringComparison.Ordinal))
        {
            var parts = condition.Substring(2).Split('#');
            var argument = Argument(type, parts[0], int.Parse(parts[1], CultureInfo.InvariantCulture), out var parameter);
            return argument is null || CageEntryContract.IsNonNull(argument, parameter!) || CageEntryContract.IsNonDefaultable(argument, settings);
        }

        if (condition.Length == 0)
        {
            return true;
        }

        return settings.ClosedEnums && condition.IndexOf('e') >= 0 ||
            settings.NonDefaultArrays && condition.IndexOf('a') >= 0;
    }

    private static ITypeSymbol? Argument(INamedTypeSymbol type, string owner, int ordinal, out ITypeParameterSymbol? parameter)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            for (var declaring = current; declaring is not null; declaring = declaring.ContainingType)
            {
                if (string.Equals(declaring.OriginalDefinition.GetDocumentationCommentId(), owner, StringComparison.Ordinal))
                {
                    parameter = declaring.TypeParameters[ordinal];
                    return declaring.TypeArguments[ordinal];
                }
            }
        }

        parameter = null;
        return null;
    }

    private static bool IsSettable(ISymbol? member, Compilation compilation) => member switch
    {
        IFieldSymbol field => !field.IsReadOnly && compilation.IsSymbolAccessibleWithin(field, compilation.Assembly),
        IPropertySymbol { SetMethod: { } setter } => compilation.IsSymbolAccessibleWithin(setter, compilation.Assembly),
        _ => false,
    };
}
