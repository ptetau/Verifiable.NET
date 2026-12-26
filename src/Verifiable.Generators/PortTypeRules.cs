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

    public static bool IsResult(ITypeSymbol type) =>
        type is INamedTypeSymbol named &&
        string.Equals(CheckedCodeRules.ContractsDefinitionName(named), "Verifiable.Contracts.Result<T, TError>", StringComparison.Ordinal);

    public static bool IsCopyConstructor(INamedTypeSymbol type, IMethodSymbol ctor) =>
        ctor.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(ctor.Parameters[0].Type, type);

    /// <summary>The public instance properties of a type, its base types' included: the port's input.</summary>
    public static List<IPropertySymbol> PublicProperties(INamedTypeSymbol type) =>
        SelfAndBases(type)
            .SelectMany(static t => t.GetMembers().OfType<IPropertySymbol>())
            .Where(static p => !p.IsStatic && !p.IsIndexer && p.DeclaredAccessibility == Accessibility.Public && p.Name != "EqualityContract")
            .GroupBy(static p => p.Name, StringComparer.Ordinal)
            .Select(static g => g.First())
            .ToList();

    /// <summary>
    /// What to write instead of <paramref name="type"/>, or null when a port carries it. The parts of a carried type are
    /// asked about in their turn.
    /// </summary>
    public static string? WhyNotCarried(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array)
        {
            return $"take `ImmutableArray<{Show(array.ElementType)}>`";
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
            ? InsteadOfFramework(named)
            : WhyNotBuilt(named);
    }

    private static bool IsKnown(INamedTypeSymbol type) =>
        !type.IsTupleType &&
        (type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T ||
         IsResult(type) ||
         TypeRefHelper.TryGetConstrainedUnderlyingType(type, out _) ||
         TypeRefHelper.IsScalarOrKnownBclType(type) ||
         TypeRefHelper.WireKindOf(type) is not null);

    private static string InsteadOfFramework(INamedTypeSymbol type)
    {
        if (type.SpecialType == SpecialType.System_Object)
        {
            return "take a concrete type: a primitive, a record, or a closed record union";
        }

        var arguments = string.Join(", ", type.TypeArguments.Select(Show));
        return type.Name switch
        {
            "List" or "IList" or "ICollection" or "IEnumerable" or "IReadOnlyCollection" =>
                $"take `ImmutableList<{(arguments.Length > 0 ? arguments : "T")}>`",
            "Dictionary" or "IDictionary" or "IReadOnlyDictionary" or "SortedDictionary" or "IImmutableDictionary" =>
                $"take `ImmutableDictionary<{arguments}>`",
            "HashSet" or "ISet" or "IReadOnlySet" or "SortedSet" or "IImmutableSet" => $"take `ImmutableHashSet<{arguments}>`",
            "Array" => "take `ImmutableArray<T>`",
            _ => UseARecord,
        };
    }

    /// <summary>Whether a gate can build <paramref name="type"/> and give it all it holds.</summary>
    private static string? WhyNotBuilt(INamedTypeSymbol type)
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

        var constructor = type.InstanceConstructors
            .Where(c => c.DeclaredAccessibility == Accessibility.Public && !IsCopyConstructor(type, c))
            .OrderByDescending(static c => c.Parameters.Length)
            .FirstOrDefault();
        return constructor is null
            ? $"give `{type.Name}` a public constructor that takes all it holds (a positional record)"
            : WhatIsLeftOut(type, constructor);
    }

    private static string? WhatIsLeftOut(INamedTypeSymbol type, IMethodSymbol constructor)
    {
        var parameters = new HashSet<string>(constructor.Parameters.Select(static p => p.Name), StringComparer.OrdinalIgnoreCase);
        var fields = SelfAndBases(type)
            .SelectMany(static t => t.GetMembers().OfType<IFieldSymbol>())
            .Where(static f => !f.IsStatic && !f.IsConst && !IsGhost(f))
            .ToList();
        var loose = fields.FirstOrDefault(f => f.DeclaredAccessibility == Accessibility.Public && !f.IsReadOnly && !parameters.Contains(f.Name));
        if (loose is not null)
        {
            return $"make the field `{type.Name}.{loose.Name}` a property `{{ get; init; }}`";
        }

        var properties = PublicProperties(type).Where(static p => !IsGhost(p) && !TypeRefHelper.HasInvariantAttribute(p)).ToList();
        // A list the type makes for itself and that a caller fills: the raw form has no place for what goes in it.
        var filled = properties.FirstOrDefault(p =>
            p.SetMethod is not { DeclaredAccessibility: Accessibility.Public } && !parameters.Contains(p.Name) && IsMutableCollection(p.Type) &&
            fields.Exists(f => SymbolEqualityComparer.Default.Equals(f.AssociatedSymbol, p)));
        if (filled is not null)
        {
            return $"make `{type.Name}.{filled.Name}` an immutable collection with `{{ get; init; }}`";
        }

        var takesSomething = parameters.Count > 0 || properties.Any(static p => p.SetMethod is { DeclaredAccessibility: Accessibility.Public });

        // A referenced assembly shows no private fields, so its public properties are what tells that it holds something.
        var holdsSomething = fields.Count > 0 || (type.Locations.All(static l => !l.IsInSource) && properties.Count > 0);
        return !takesSomething && holdsSomething
            ? $"give `{type.Name}` a public constructor that takes all it holds (a positional record)"
            : null;
    }

    private static bool IsMutableCollection(ITypeSymbol type) =>
        type is IArrayTypeSymbol ||
        (type.TypeKind == TypeKind.Class && CheckedCodeRules.FrameworkNamespace(type) == "System.Collections.Generic");

    private static bool IsGhost(ISymbol member) =>
        TypeRefHelper.HasGhostAttribute(member) ||
        (member is IFieldSymbol { AssociatedSymbol: { } property } && TypeRefHelper.HasGhostAttribute(property));

    private static IEnumerable<INamedTypeSymbol> SelfAndBases(INamedTypeSymbol type)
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
