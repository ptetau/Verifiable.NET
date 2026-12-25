using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>
/// What a library's build records of a default it cannot show a caller (#366): when it may break a fact. Empty: always.
/// Otherwise only under the caller's settings (<c>e</c>: closed enums, <c>a</c>: non-default arrays), or for the type
/// argument of the parameter named after <c>p:</c>.
/// </summary>
internal static partial class StorageAnalysis
{
    /// <summary>The condition under which the default of <paramref name="member"/> may break a fact, or null when it never does.</summary>
    internal static string? Risk(ISymbol member, ITypeSymbol type, Compilation compilation)
    {
        if (type is ITypeParameterSymbol { DeclaringType: { } owner } parameter && type.NullableAnnotation != NullableAnnotation.Annotated)
        {
            return $"p:{owner.OriginalDefinition.GetDocumentationCommentId()}#{parameter.Ordinal.ToString(CultureInfo.InvariantCulture)}";
        }

        return HasContract(member, "NonDefaultAttribute") ? string.Empty : RiskOf(type, compilation, [with(SymbolEqualityComparer.Default)]);
    }

    private static string? RiskOf(ITypeSymbol type, Compilation compilation, HashSet<ITypeSymbol> visited)
    {
        if (type.NullableAnnotation == NullableAnnotation.Annotated || type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return null;
        }

        if (type is ITypeParameterSymbol)
        {
            return string.Empty;
        }

        if (type.IsReferenceType)
        {
            // A string is not assumed not null (#268), and neither is a reference of a file without nullable annotations.
            return type.NullableAnnotation == NullableAnnotation.NotAnnotated && type.SpecialType != SpecialType.System_String ? string.Empty : null;
        }

        return type is INamedTypeSymbol named ? RiskOfValue(named, compilation, visited) : null;
    }

    private static string? RiskOfValue(INamedTypeSymbol type, Compilation compilation, HashSet<ITypeSymbol> visited)
    {
        if (type.TypeKind == TypeKind.Enum)
        {
            return RiskOfEnum(type);
        }

        if (string.Equals(type.OriginalDefinition.ToDisplayString(), "System.Collections.Immutable.ImmutableArray<T>", StringComparison.Ordinal))
        {
            return "a";
        }

        if (HasRule(type))
        {
            return string.Empty;
        }

        return IsOpaque(type, compilation) || !visited.Add(type) ? null : RiskOfParts(type, compilation, visited);
    }

    /// <summary>An alias, a refined type or a type with an <c>[Invariant]</c>.</summary>
    private static bool HasRule(INamedTypeSymbol type) =>
        HasContract(type, "TypeAliasAttribute") || HasContract(type, "RefinedAttribute") ||
        type.GetMembers().Any(m => HasContract(m, "InvariantAttribute"));

    /// <summary>A primitive or a .NET struct: nothing is assumed of its parts.</summary>
    private static bool IsOpaque(INamedTypeSymbol type, Compilation compilation) =>
        !type.IsTupleType && (type.SpecialType != SpecialType.None || ConstructionSets.IsTrusted(type, compilation));

    private static string? RiskOfParts(INamedTypeSymbol type, Compilation compilation, HashSet<ITypeSymbol> visited)
    {
        var found = string.Empty;
        foreach (var (member, part) in Parts(type, compilation))
        {
            var risk = HasContract(member, "NonDefaultAttribute") ? string.Empty : RiskOf(part, compilation, visited);
            if (risk is { Length: 0 })
            {
                return risk;
            }

            found += risk;
        }

        return found.Length > 0 ? new string(found.Distinct().OrderBy(static c => c).ToArray()) : null;
    }

    /// <summary>The fields a struct is made of; another assembly's private ones are not imported, so its properties stand for them.</summary>
    private static IEnumerable<(ISymbol Member, ITypeSymbol Type)> Parts(INamedTypeSymbol type, Compilation compilation)
    {
        if (type.IsTupleType)
        {
            return type.TupleElements.Select(static e => ((ISymbol)e, e.Type));
        }

        var fields = type.GetMembers().OfType<IFieldSymbol>().Where(static f => !f.IsStatic).Select(static f => ((ISymbol)f, f.Type));
        return SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly)
            ? fields
            : fields.Concat(type.GetMembers().OfType<IPropertySymbol>().Where(static p => !p.IsStatic && !p.IsIndexer).Select(static p => ((ISymbol)p, p.Type)));
    }

    /// <summary>A closed enum with no member 0: closed by its <c>[Verifiable]</c>, or by the caller's setting.</summary>
    private static string? RiskOfEnum(INamedTypeSymbol type)
    {
        var values = type.GetMembers().OfType<IFieldSymbol>().Where(static f => f.HasConstantValue).ToList();
        if (values.Count == 0 || values.Exists(static f => Convert.ToDecimal(f.ConstantValue, CultureInfo.InvariantCulture) == 0m) ||
            type.GetAttributes().Any(static a => string.Equals(a.AttributeClass?.ToDisplayString(), "System.FlagsAttribute", StringComparison.Ordinal)))
        {
            return null;
        }

        return HasContract(type, "VerifiableAttribute") ? string.Empty : "e";
    }

    private static bool HasContract(ISymbol symbol, string attribute) =>
        symbol.GetAttributes().Any(a => a.AttributeClass is { } type && CheckedCodeRules.IsContracts(type) &&
            string.Equals(type.Name, attribute, StringComparison.Ordinal));
}
