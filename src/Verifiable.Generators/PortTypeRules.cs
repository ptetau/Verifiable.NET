using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Verifiable.Shared;

#if VERIFIABLE_ANALYZERS
namespace Verifiable.Analyzers.GeneratorReplay;
#else
namespace Verifiable.Generators;
#endif

/// <summary>
/// Which types an <c>[InboundPort]</c> port carries. A port never drops part of its input, or passes it unchecked,
/// without a message (docs/decisions/0012): every other type is VER210, with what to write instead.
/// </summary>
internal static class PortTypeRules
{
    private const string UseARecord = "declare a record of your own with the parts you need, and take that";

    /// <summary>The immutable collection that means what a .NET collection of each name means.</summary>
    private static readonly Dictionary<string, string> Immutable = new(StringComparer.Ordinal)
    {
        ["List"] = "ImmutableList",
        ["IList"] = "ImmutableList",
        ["ICollection"] = "ImmutableList",
        ["IEnumerable"] = "ImmutableList",
        ["IReadOnlyCollection"] = "ImmutableList",
        ["Dictionary"] = "ImmutableDictionary",
        ["IDictionary"] = "ImmutableDictionary",
        ["IReadOnlyDictionary"] = "ImmutableDictionary",
        ["IImmutableDictionary"] = "ImmutableDictionary",
        ["SortedDictionary"] = "ImmutableSortedDictionary",
        ["HashSet"] = "ImmutableHashSet",
        ["ISet"] = "ImmutableHashSet",
        ["IReadOnlySet"] = "ImmutableHashSet",
        ["IImmutableSet"] = "ImmutableHashSet",
        ["SortedSet"] = "ImmutableSortedSet",
    };

    public static bool IsResult(ITypeSymbol type) =>
        type is INamedTypeSymbol named &&
        string.Equals(CheckedCodeRules.ContractsDefinitionName(named), "Verifiable.Contracts.Result<T, TError>", StringComparison.Ordinal);

    public static bool IsCopyConstructor(INamedTypeSymbol type, IMethodSymbol ctor) =>
        ctor.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(ctor.Parameters[0].Type, type);

    /// <summary>The public instance properties of a type, its base types' included: the port's input.</summary>
    public static List<IPropertySymbol> PublicProperties(INamedTypeSymbol type) =>
        SelfAndBases(type)
            .SelectMany(static t => t.GetMembers().OfType<IPropertySymbol>())
            .Where(static p => !p.IsStatic && !p.IsIndexer && p.DeclaredAccessibility == Accessibility.Public && !string.Equals(p.Name, "EqualityContract", StringComparison.Ordinal))
            .GroupBy(static p => p.Name, StringComparer.Ordinal)
            .Select(static g => g.First())
            .ToList();

    /// <summary>
    /// What to write instead of <paramref name="type"/>, or null when a port carries it. The parts of a carried type are
    /// asked about in their turn.
    /// </summary>
    public static string? WhyNotCarried(ITypeSymbol type, Compilation compilation)
    {
        if (type is IArrayTypeSymbol)
        {
            return $"take `{Instead(type, compilation)}`";
        }

        if (type is not INamedTypeSymbol named || type.TypeKind == TypeKind.Dynamic)
        {
            return "take a concrete type: a primitive, a record, or an immutable collection";
        }

        if (IsKnown(named))
        {
            return null;
        }

        return CheckedCodeRules.FrameworkName(named).Length > 0 || named.IsTupleType
            ? InsteadOfFramework(named, compilation)
            : WhyNotBuilt(named, compilation);
    }

    /// <summary>Whether the port takes <paramref name="type"/> apart by a rule of its own, not by its constructor.</summary>
    private static bool IsKnown(INamedTypeSymbol type) =>
        !type.IsTupleType && (HasItsOwnRule(type) || IsValueOfTheWire(type));

    private static bool HasItsOwnRule(INamedTypeSymbol type) =>
        IsResult(type) || TypeRefHelper.TryGetConstrainedUnderlyingType(type, out _);

    private static bool IsValueOfTheWire(INamedTypeSymbol type) =>
        type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T ||
        TypeRefHelper.IsScalarOrKnownBclType(type) ||
        TypeRefHelper.WireKindOf(type) is not null;

    private static string InsteadOfFramework(INamedTypeSymbol type, Compilation compilation)
    {
        if (type.SpecialType == SpecialType.System_Object)
        {
            return "take a concrete type: a primitive, a record, or a closed record union";
        }

        if (string.Equals(type.Name, "Array", StringComparison.Ordinal))
        {
            return "take `ImmutableArray<T>`, with `T` a type a port carries";
        }

        return Immutable.ContainsKey(type.Name) ? $"take `{Instead(type, compilation)}`" : UseARecord;
    }

    /// <summary>
    /// The type to take where <paramref name="type"/> was written: its collections made immutable ones of the same meaning,
    /// at any depth, and <c>T</c> where no type name can be offered.
    /// </summary>
    private static string Instead(ITypeSymbol type, Compilation compilation)
    {
        if (type is IArrayTypeSymbol array)
        {
            return OfArray(array, compilation);
        }

        var named = type as INamedTypeSymbol;
        if (named is not null && CollectionNameOf(named) is { } collection)
        {
            return named.TypeArguments.Length == 0 ? $"{collection}<T>" : $"{collection}<{string.Join(", ", named.TypeArguments.Select(a => Instead(a, compilation)))}>";
        }

        return WhyNotCarried(type, compilation) is null ? Show(type) : "T";
    }

    /// <summary>The type to write for a stored value of <paramref name="type"/>: one a port carries, where one means the same.</summary>
    public static string Writable(ITypeSymbol type, Compilation compilation)
    {
        // A builder is written as what it builds.
        if (type is INamedTypeSymbol { Name: "Builder", ContainingType: { } built } && CheckedCodeRules.FrameworkName(built).Length > 0)
        {
            return Show(built);
        }

        if (string.Equals(CheckedCodeRules.FrameworkName(type), "System.Text.StringBuilder", StringComparison.Ordinal))
        {
            return "string";
        }

        var instead = Instead(type, compilation);
        return string.Equals(instead, "T", StringComparison.Ordinal) ? Show(type) : instead;
    }

    // A multi-dimensional array is rows of rows: a flat list would lose its sizes.
    private static string OfArray(IArrayTypeSymbol array, Compilation compilation)
    {
        var element = Instead(array.ElementType, compilation);
        if (array.Rank == 1)
        {
            return $"ImmutableArray<{element}>";
        }

        return Enumerable.Range(0, array.Rank).Aggregate(element, static (inner, _) => $"ImmutableList<{inner}>");
    }

    private static string? CollectionNameOf(INamedTypeSymbol type)
    {
        if (TypeRefHelper.WireKindOf(type) is TypeRefHelper.WireKind.Collection or TypeRefHelper.WireKind.Dictionary)
        {
            return type.Name;
        }

        return CheckedCodeRules.FrameworkName(type).Length > 0 && Immutable.TryGetValue(type.Name, out var immutable) ? immutable : null;
    }

    /// <summary>Whether a gate can build <paramref name="type"/> and give it all it holds.</summary>
    private static string? WhyNotBuilt(INamedTypeSymbol type, Compilation compilation)
    {
        if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct) || type.IsRefLikeType)
        {
            return UseARecord;
        }

        if (TypeRefHelper.TryGetClosedUnionCases(type, out _))
        {
            return null;
        }

        if (type.IsAbstract || SelfAndBases(type).Any(static t => CheckedCodeRules.FrameworkName(t).Length > 0))
        {
            return UseARecord;
        }

        var constructor = ChosenConstructor(type);
        return constructor is null
            ? $"give `{type.Name}` a public constructor that takes all it holds (a positional record)"
            : PortStoredMembers.WhyLeftOut(type, constructor, compilation);
    }

    /// <summary>The constructor a gate calls: the public one with the most parameters.</summary>
    public static IMethodSymbol? ChosenConstructor(INamedTypeSymbol type) =>
        type.InstanceConstructors
            .Where(c => c.DeclaredAccessibility == Accessibility.Public && !IsCopyConstructor(type, c) &&
                c.Parameters.All(static p => p.RefKind is RefKind.None or RefKind.In))
            .OrderByDescending(static c => c.Parameters.Length)
            .FirstOrDefault();

    public static IEnumerable<INamedTypeSymbol> SelfAndBases(INamedTypeSymbol type)
    {
        for (var current = type;
             current is not null && current.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType);
             current = current.BaseType)
        {
            yield return current;
        }
    }

    private static string Show(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
}
