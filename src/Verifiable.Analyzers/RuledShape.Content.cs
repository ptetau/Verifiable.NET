using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>Whether what a part holds can change once it is stored, at any depth.</summary>
internal static partial class RuledShape
{
    private static void AddContentReasons(Compilation compilation, INamedTypeSymbol type, List<string> reasons)
    {
        for (var cur = type; cur is { SpecialType: not (SpecialType.System_Object or SpecialType.System_ValueType) }; cur = cur.BaseType)
        {
            if (cur.GetMembers().OfType<IEventSymbol>().FirstOrDefault(e => !e.IsStatic) is { } raised)
            {
                reasons.Add($"subscribing to the event `{raised.Name}` changes the value: remove it");
            }

            foreach (var field in cur.GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsStatic && !f.IsConst))
            {
                var name = field.AssociatedSymbol?.Name ?? field.Name;
                if (field.RefKind != RefKind.None)
                {
                    reasons.Add($"`{name}` is a `ref` field, a window on a variable that can change: store the value itself");
                }
                else if (WhyContentCanChange(compilation, field.Type, NewTypeSet(), openArguments: true) is { } why)
                {
                    reasons.Add($"`{name}` can change after the check: {why}");
                }
            }
        }
    }

    private static void AddArgumentReasons(Compilation compilation, INamedTypeSymbol type, List<string> reasons)
    {
        for (INamedTypeSymbol? cur = type; cur is not null; cur = cur.ContainingType)
        {
            foreach (var argument in cur.TypeArguments)
            {
                if (WhyContentCanChange(compilation, argument, NewTypeSet(), openArguments: false) is { } why)
                {
                    reasons.Add($"a type argument can change after the check: {why}");
                }
            }
        }
    }

    private static HashSet<ITypeSymbol> NewTypeSet() => [with(SymbolEqualityComparer.Default)];

    /// <summary>Whether a value of <paramref name="type"/> never changes, whatever its type arguments hold, as a library records.</summary>
    internal static bool NeverChanges(Compilation compilation, ITypeSymbol type) =>
        WhyContentCanChange(compilation, type, NewTypeSet(), openArguments: true) is null;

    /// <summary>
    /// Why a value of <paramref name="type"/> may change after it is stored, or null when it cannot. With
    /// <paramref name="openArguments"/>, a type parameter is taken as fixed: whoever gives the argument judges it.
    /// </summary>
    private static string? WhyContentCanChange(Compilation compilation, ITypeSymbol type, HashSet<ITypeSymbol> visited, bool openArguments)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            type = nullable.TypeArguments[0];
        }

        var shown = $"`{type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}`";
        if (type is ITypeParameterSymbol)
        {
            return openArguments ? null : $"{shown} is a type parameter, which may be anything: use a type that cannot change";
        }

        if (WhyListed(type, shown) is { } listed)
        {
            return listed;
        }

        if (IsPlainValue(type))
        {
            return null;
        }

        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct, SpecialType: SpecialType.None } named)
        {
            return $"{shown} may be any implementation or object, a mutable one too: use an immutable type, such as `ImmutableArray<T>`";
        }

        return visited.Add(named) ? WhyNamedCanChange(compilation, named, shown, visited, openArguments) : null;
    }

    /// <summary>An enum, or one of the built-in values (a number, a <see langword="string"/>) that cannot change.</summary>
    private static bool IsPlainValue(ITypeSymbol type)
    {
        if (type.TypeKind is TypeKind.Enum or TypeKind.Interface)
        {
            return type.TypeKind == TypeKind.Enum;
        }

        return type.SpecialType switch
        {
            SpecialType.None or SpecialType.System_Object => false,
            SpecialType.System_ValueType or SpecialType.System_Enum => false,
            var other => other != SpecialType.System_Array,
        };
    }

    /// <summary>The types the other rules already list as mutable.</summary>
    private static string? WhyListed(ITypeSymbol type, string shown)
    {
        if (StorageAnalysis.IsView(type))
        {
            return $"{shown} is an array or a view of memory: use `ImmutableArray<T>`";
        }

        if (StorageAnalysis.IsMutableCollectionType(type, out _))
        {
            return $"{shown} is a mutable collection: use an `Immutable*` one";
        }

        return type.TypeKind == TypeKind.Delegate || StorageAnalysis.IsUnsafeType(type) || StorageAnalysis.IsSharedStateType(type, out _)
            ? $"{shown} is a delegate, a pointer or shared state: store data instead"
            : null;
    }

    private static string? WhyNamedCanChange(Compilation compilation, INamedTypeSymbol type, string shown, HashSet<ITypeSymbol> visited, bool openArguments)
    {
        for (INamedTypeSymbol? cur = type; cur is not null; cur = cur.ContainingType)
        {
            if (cur.TypeArguments.Select(a => WhyContentCanChange(compilation, a, visited, openArguments)).FirstOrDefault(w => w is not null) is { } held)
            {
                return held;
            }
        }

        // The contracts library's types, and .NET's: only their type arguments, judged above, and which .NET type it is.
        if (ConstructionSets.IsTrusted(type, compilation))
        {
            return CheckedCodeRules.IsContracts(type) || IsUnchangeableFrameworkType(type)
                ? null
                : $"{shown} is a .NET type not known to be unchangeable";
        }

        if (type is { TypeKind: TypeKind.Class, IsSealed: false })
        {
            return $"{shown} is not sealed, so it may be a derived class that changes: write `sealed`";
        }

        if (!SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly))
        {
            return IsRecorded(type, FixedRecord) ? null : $"the build of the library of {shown} did not record that it cannot change";
        }

        return WhyFieldsCanChange(compilation, type, shown, visited, openArguments);
    }

    /// <summary>
    /// The .NET types that hold what they were given and no more: the immutable and frozen collections, and the plain structs of
    /// <c>System</c> (its views of memory are listed before this). A nested one, such as an enumerator, holds a cursor.
    /// </summary>
    private static bool IsUnchangeableFrameworkType(INamedTypeSymbol type)
    {
        if (type.ContainingType is not null)
        {
            return false;
        }

        var space = type.ContainingNamespace.ToDisplayString();
        if (space is "System.Collections.Immutable" or "System.Collections.Frozen" || type.ToDisplayString() is "System.Uri" or "System.Version")
        {
            return true;
        }

        return type.IsValueType && (space is "System" or "System.Numerics" || string.Equals(type.MetadataName, "KeyValuePair`2", StringComparison.Ordinal));
    }

    private static string? WhyFieldsCanChange(Compilation compilation, INamedTypeSymbol type, string shown, HashSet<ITypeSymbol> visited, bool openArguments)
    {
        if (StorageAnalysis.TryGetConstrainedUnderlying(type, out var underlying, out _) &&
            WhyContentCanChange(compilation, underlying!, visited, openArguments) is { } held)
        {
            return held;
        }

        for (var cur = type; cur is { SpecialType: not (SpecialType.System_Object or SpecialType.System_ValueType) }; cur = cur.BaseType)
        {
            if (WhyOwnFieldsCanChange(compilation, cur, shown, visited, openArguments) is { } why)
            {
                return why;
            }
        }

        return null;
    }

    private static string? WhyOwnFieldsCanChange(Compilation compilation, INamedTypeSymbol type, string shown, HashSet<ITypeSymbol> visited, bool openArguments)
    {
        // A struct is stored by value, so only what its fields refer to can change. A class is one object.
        var shared = !type.IsValueType;
        if (shared && HoldsHiddenState(type))
        {
            return $"{shown} holds state that can change";
        }

        foreach (var field in type.GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsStatic && !f.IsConst))
        {
            if (field.RefKind != RefKind.None || shared && !field.IsReadOnly)
            {
                return $"{shown} has `{field.AssociatedSymbol?.Name ?? field.Name}`, which can change: make it get-only or `readonly`";
            }

            if (WhyContentCanChange(compilation, field.Type, visited, openArguments) is { } why)
            {
                return why;
            }
        }

        return null;
    }

    /// <summary>State no field shows: an event, or a parameter a class's primary constructor captures.</summary>
    private static bool HoldsHiddenState(INamedTypeSymbol type) =>
        type.GetMembers().OfType<IEventSymbol>().Any(e => !e.IsStatic) ||
        !type.IsRecord && type.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is ClassDeclarationSyntax { ParameterList: not null });
}
