using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;

namespace Verifiable.Analyzers;

/// <summary>
/// Closed families of records (#368): an abstract record that nothing can derive from but the sealed records of its own
/// project. The prover tells their cases apart, and the entry check (<see cref="CageEntryContract.Describe"/>) looks at the
/// case a value is, so both ask here which records those are.
/// </summary>
internal static class ClosedFamily
{
    private static readonly ConditionalWeakTable<IAssemblySymbol, ILookup<ISymbol?, INamedTypeSymbol>> Derived = new();

    /// <summary>
    /// The cases whose rules a reader of a <paramref name="type"/> may assume, none when it is not a closed family. A family of a
    /// referenced assembly is taken as closed where nothing seen here says it is not: which of its members are
    /// <see langword="internal"/> is not always known here, and more cases only means that more is checked.
    /// </summary>
    internal static IReadOnlyList<INamedTypeSymbol> CasesOf(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol family || !CanBeOne(family))
        {
            return [];
        }

        var members = DerivedFrom(family);
        var open = family.Locations.Any(l => l.IsInSource) ? WhyOpen(family, members) : WhyShapeIsOpen(family, members);
        return open is null && WhyRecursive(family, members) is null ? members : [];
    }

    /// <summary>Whether <paramref name="type"/> is an abstract record, the only kind of type that can be a closed family.</summary>
    internal static bool CanBeOne(INamedTypeSymbol type) => type is { IsRecord: true, IsAbstract: true, TypeKind: TypeKind.Class };

    /// <summary>The records of the family's own assembly that derive from it.</summary>
    internal static List<INamedTypeSymbol> DerivedFrom(INamedTypeSymbol family) =>
        [.. Derived.GetValue(family.ContainingAssembly, a => TypesIn(a.GlobalNamespace)
            .ToLookup(t => (ISymbol?)t.BaseType?.OriginalDefinition, SymbolEqualityComparer.Default))[family.OriginalDefinition]];

    private static IEnumerable<INamedTypeSymbol> TypesIn(INamespaceOrTypeSymbol scope) =>
        scope.GetMembers().OfType<INamespaceOrTypeSymbol>()
            .SelectMany(member => member is INamedTypeSymbol type ? TypesIn(type).Prepend(type) : TypesIn(member));

    /// <summary>Why a value of the family, declared in the project being built, may be something other than one of <paramref name="members"/>, or null.</summary>
    internal static string? WhyOpen(INamedTypeSymbol family, List<INamedTypeSymbol> members)
    {
        if (WhyShapeIsOpen(family, members) is { } reason)
        {
            return reason;
        }

        // A private constructor is not enough: a record's copy constructor is protected, and a record elsewhere can call it.
        return CfgSsaLowerer.IsVisibleOutsideTheAssembly(family) && !HasMemberOnlyItsAssemblyCanOverride(family)
            ? $"another assembly can derive from '{family.Name}': make it `internal` with no [InternalsVisibleTo], or give it an " +
              "`internal abstract` member that each case overrides"
            : null;
    }

    private static string? WhyShapeIsOpen(INamedTypeSymbol family, List<INamedTypeSymbol> members)
    {
        if (members.Count == 0)
        {
            return $"no record derives from '{family.Name}'";
        }

        if (HasTypeParameters(family) || members.Exists(HasTypeParameters))
        {
            return $"'{family.Name}' or a record that derives from it is generic, which is not supported yet";
        }

        return members.Find(m => !m.IsSealed) is { } open
            ? $"'{open.Name}' derives from '{family.Name}' and is not sealed, so other records can derive from it: write `sealed`"
            : null;
    }

    /// <summary>Why the family has no finite shape: a case holds a value of the family again.</summary>
    internal static string? WhyRecursive(INamedTypeSymbol family, List<INamedTypeSymbol> members)
    {
        HashSet<ITypeSymbol> ofFamily = [with(SymbolEqualityComparer.Default), .. members, family];
        return members.Find(m => Holds(m, ofFamily, [with(SymbolEqualityComparer.Default)])) is { } member
            ? $"'{member.Name}' holds a value of '{family.Name}' again, directly or inside another type, which is not supported yet"
            : null;
    }

    private static bool HasTypeParameters(INamedTypeSymbol type)
    {
        for (var t = type; t is not null; t = t.ContainingType)
        {
            if (t.Arity > 0) return true;
        }
        return false;
    }

    /// <summary>An abstract member that code of another assembly can't see, so no record there can override it and be made.</summary>
    private static bool HasMemberOnlyItsAssemblyCanOverride(INamedTypeSymbol family) =>
        family.GetMembers().Any(m => m.IsAbstract &&
            m.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedAndInternal &&
            !CfgSsaLowerer.IsVisibleOutsideTheAssembly(m));

    /// <summary>Whether a value of <paramref name="type"/> can hold, at any depth, a value of one of <paramref name="wanted"/>.</summary>
    private static bool Holds(ITypeSymbol type, HashSet<ITypeSymbol> wanted, HashSet<ITypeSymbol> seen)
    {
        if (!seen.Add(type))
        {
            return false;
        }

        IEnumerable<ITypeSymbol> parts = type switch
        {
            IArrayTypeSymbol array => [array.ElementType],
            INamedTypeSymbol named => named.TypeArguments.Concat(named.SpecialType == SpecialType.None ? FieldTypes(named) : []),
            _ => [],
        };
        return parts.Any(p => wanted.Contains(p) || Holds(p, wanted, seen));
    }

    private static IEnumerable<ITypeSymbol> FieldTypes(INamedTypeSymbol type)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            foreach (var member in t.GetMembers().Where(m => !m.IsStatic))
            {
                if (member is IFieldSymbol field) yield return field.Type;
                if (member is IPropertySymbol property) yield return property.Type;
            }
        }
    }
}
