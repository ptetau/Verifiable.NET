using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers;

/// <summary>
/// Whether the <see langword="default"/> of a type breaks a fact code assumes of it. The one judge of it: the analyzers ask
/// it under the caller's settings, and a library's build asks it under each of them (#366).
/// </summary>
internal static partial class StorageAnalysis
{
    internal const string VerifiableAttr = "Verifiable.Contracts.VerifiableAttribute";

    internal const string NonDefaultAttr = "Verifiable.Contracts.NonDefaultAttribute";

    internal const string InvariantAttr = "Verifiable.Contracts.InvariantAttribute";

    /// <summary>
    /// The declared values of <paramref name="type"/> when it is a closed enum: a <c>[Verifiable]</c> enum (by name, #250: a
    /// match only gives up values), or any enum with <paramref name="closedEnums"/>, that is not <c>[Flags]</c> and has members.
    /// Null for any other type.
    /// </summary>
    internal static IReadOnlyList<BigInteger>? ClosedEnumValues(ITypeSymbol type, bool closedEnums)
    {
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Enum } named ||
            named.GetAttributes().Any(a => string.Equals(a.AttributeClass?.ToDisplayString(), "System.FlagsAttribute", StringComparison.Ordinal)) ||
            (!closedEnums && !HasAttribute(named, VerifiableAttr)))
        {
            return null;
        }

        var seen = new HashSet<BigInteger>();
        var values = new List<BigInteger>();
        foreach (var field in named.GetMembers().OfType<IFieldSymbol>())
        {
            if (field.IsConst && field.HasConstantValue && field.ConstantValue is not null)
            {
                var value = ConvertToBigInteger(field.ConstantValue);
                if (seen.Add(value))
                {
                    values.Add(value);
                }
            }
        }

        return values.Count == 0 ? null : values;
    }

    /// <summary>
    /// Whether the <see langword="default"/> value of <paramref name="type"/> may break a fact the prover assumes of a value of the type:
    /// a type alias or a struct with <c>[Invariant]</c> members (its rule is not known to admit the default), a closed enum
    /// with no member 0, an <c>ImmutableArray</c> when every one is non-default, and a struct, tuple or record struct with a part
    /// that is one of these, or that is a reference its type says is not null. A reference type's default is null, which
    /// <c>CageEntryFact.NonNull</c> covers where it is passed. <c>Result&lt;T, TError&gt;</c>'s default is a failure whose
    /// payload is not read.
    /// </summary>
    internal static bool IsNonDefaultable(ITypeSymbol type, CageEntrySettings settings) =>
        IsNonDefaultableCore(type, settings, [with(SymbolEqualityComparer.IncludeNullability)], 0);

    private static bool IsNonDefaultableCore(ITypeSymbol type, CageEntrySettings settings, Dictionary<ITypeSymbol, int> visited, int depth)
    {
        if (!IsFollowed(type, visited, depth) || type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return false;
        }

        if (DecidedByType(type, settings) is { } decided)
        {
            return decided;
        }

        if (type is INamedTypeSymbol { IsTupleType: true } tuple)
        {
            return tuple.TupleElements.Any(e => IsNonNull(e.Type, e.CorrespondingTupleField?.OriginalDefinition.Type ?? e.Type) || IsNonDefaultableCore(e.Type, settings, visited, depth + 1));
        }

        if (type.TypeKind == TypeKind.Enum || Bcl.BclTrust.IsFrameworkType(type) || IsResult(type))
        {
            return false;
        }

        return InstanceFields(type).Any(field => IsUnsafeDefaultField(field, settings, visited, depth)) || HasImportedNonDefaultProperty(type, settings);
    }

    /// <summary>The answer where the type itself gives it: a closed enum, an <c>ImmutableArray</c> or a type with a rule.</summary>
    private static bool? DecidedByType(ITypeSymbol type, CageEntrySettings settings)
    {
        if (ClosedEnumValues(type, settings.ClosedEnums) is { } values)
        {
            return !values.Contains(BigInteger.Zero);
        }

        if (IsImmutableArrayType(type))
        {
            return settings.NonDefaultArrays;
        }

        return TryGetConstrainedUnderlying(type, out _, out _) || GetInvariantMembers(type).Count > 0 ? true : null;
    }

    /// <summary>
    /// Whether the parts of <paramref name="type"/>, met <paramref name="depth"/> parts down, are to be followed: a struct
    /// within the depth cap, not yet followed from as near the top. A type met again nearer the top is followed again, since
    /// the depth cap cut its parts short the first time (#364).
    /// </summary>
    private static bool IsFollowed(ITypeSymbol type, Dictionary<ITypeSymbol, int> visited, int depth)
    {
        if (!type.IsValueType || type is ITypeParameterSymbol || depth > MaxDepth)
        {
            return false;
        }

        if (visited.TryGetValue(type, out var at) && at <= depth)
        {
            return false;
        }

        visited[type] = depth;
        return true;
    }

    /// <summary>Whether the <see langword="default"/> value of <paramref name="field"/> may break a fact: see <see cref="IsNonDefaultable"/>.</summary>
    private static bool IsUnsafeDefaultField(IFieldSymbol field, CageEntrySettings settings, Dictionary<ITypeSymbol, int> visited, int depth) =>
        IsNonNull(field.Type, field.OriginalDefinition.Type) ||
        (!settings.NonDefaultArrays && IsNonDefaultField(field)) ||
        IsNonDefaultableCore(field.Type, settings, visited, depth + 1);

    /// <summary>Whether a value of <paramref name="type"/> (declared as <paramref name="declared"/>) is assumed not null: <c>CageEntryFact.NonNull</c>.</summary>
    internal static bool IsNonNull(ITypeSymbol type, ITypeSymbol declared)
    {
        if (type.NullableAnnotation != NullableAnnotation.NotAnnotated)
        {
            return false;
        }

        if (type is ITypeParameterSymbol typeParameter)
        {
            return !typeParameter.HasValueTypeConstraint && !typeParameter.HasUnmanagedTypeConstraint;
        }

        if (!type.IsReferenceType)
        {
            return false;
        }

        // A string is assumed not null only as the value of a type parameter whose type argument is not nullable (#268).
        return type.SpecialType != SpecialType.System_String || declared is ITypeParameterSymbol;
    }

    /// <summary>
    /// How many parts down from a value the entry facts are checked. The prover assumes none deeper (#402): the one
    /// limit of both, so they cannot drift apart.
    /// </summary>
    internal const int MaxDepth = 8;

    /// <summary>The stored instance fields of <paramref name="type"/> and its base types (auto-properties' backing fields too).</summary>
    internal static IEnumerable<IFieldSymbol> InstanceFields(ITypeSymbol type)
    {
        for (var cur = type; cur is not null && cur.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType); cur = cur.BaseType)
        {
            foreach (var field in cur.GetMembers().OfType<IFieldSymbol>())
            {
                if (!field.IsStatic && !field.IsConst)
                {
                    yield return field;
                }
            }
        }
    }

    /// <summary>Another assembly's private fields are not imported, so a struct's properties stand for them.</summary>
    private static bool HasImportedNonDefaultProperty(ITypeSymbol type, CageEntrySettings settings) =>
        !type.Locations.Any(l => l.IsInSource) && type.GetMembers().OfType<IPropertySymbol>()
            .Any(p => !p.IsStatic && IsNonDefaultMember(p, p.ContainingType, settings.NonDefaultArrays));

    /// <summary>Whether a field (or the property it backs) is marked <c>[NonDefault]</c>.</summary>
    internal static bool IsNonDefaultField(IFieldSymbol field) =>
        IsNonDefaultMember(field.AssociatedSymbol ?? field, field.ContainingType, globalNonDefault: false);

    internal static bool IsResult(ITypeSymbol type) =>
        type is INamedTypeSymbol named &&
        string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsDefinitionName(named), "Verifiable.Contracts.Result<T, TError>", StringComparison.Ordinal);

    internal static bool TryGetConstrainedUnderlying(ITypeSymbol type, out ITypeSymbol? underlying, out string? description)
    {
        var rule = (type as INamedTypeSymbol)?.GetAttributes().FirstOrDefault(IsConstraint);
        underlying = rule?.AttributeClass?.TypeArguments[0];
        description = rule is { ConstructorArguments.Length: >= 1 } ? rule.ConstructorArguments[0].Value as string : null;
        return rule is not null;
    }

    private static bool IsConstraint(AttributeData attribute) =>
        attribute.AttributeClass is { IsGenericType: true, TypeArguments.Length: 1 } type &&
        Verifiable.Shared.CheckedCodeRules.ContractsName(type.ConstructedFrom)
            is "Verifiable.Contracts.TypeAliasAttribute<TUnderlying>" or "Verifiable.Contracts.RefinedAttribute<TUnderlying>";

    internal static IReadOnlyList<ISymbol> GetInvariantMembers(ITypeSymbol type)
    {
        var list = new List<ISymbol>();
        if (type is not INamedTypeSymbol named)
        {
            return list;
        }

        var stack = new Stack<INamedTypeSymbol>();
        for (var cur = named; cur is not null && cur.SpecialType != SpecialType.System_Object && cur.SpecialType != SpecialType.System_ValueType; cur = cur.BaseType)
        {
            stack.Push(cur);
        }

        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            list.AddRange(cur.GetMembers().OfType<IMethodSymbol>().Where(IsInvariantMethod));
            list.AddRange(cur.GetMembers().OfType<IPropertySymbol>().Where(IsInvariantProperty));
        }

        return list;
    }

    private static bool IsInvariantMethod(IMethodSymbol method) =>
        method is { IsStatic: false, MethodKind: MethodKind.Ordinary, Parameters.Length: 0, ReturnType.SpecialType: SpecialType.System_Boolean } &&
        HasAttribute(method, InvariantAttr);

    private static bool IsInvariantProperty(IPropertySymbol property) =>
        property is { IsStatic: false, IsIndexer: false, Type.SpecialType: SpecialType.System_Boolean } && HasAttribute(property, InvariantAttr);

    /// <summary>
    /// Whether <paramref name="symbol"/> has the attribute. An attribute of namespace <c>Verifiable.Contracts</c> counts only
    /// when the <c>Verifiable.Contracts</c> assembly declares it (#250): a look-alike declared in source or in another
    /// assembly is no <c>[Verifiable]</c>, <c>[Unverifiable]</c>, <c>[PureAxiom]</c>, <c>[Ghost]</c> or <c>[Invariant]</c>.
    /// </summary>
    internal static bool HasAttribute(ISymbol symbol, string metadataFullName) =>
        symbol.GetAttributes().Any(a => string.Equals(Verifiable.Shared.CheckedCodeRules.BelievedAttributeName(a.AttributeClass), metadataFullName, StringComparison.Ordinal));

    internal static bool IsImmutableArrayType(ITypeSymbol? type) =>
        type is INamedTypeSymbol named &&
        named.IsGenericType &&
        string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(named.OriginalDefinition), "System.Collections.Immutable.ImmutableArray<T>", StringComparison.Ordinal);

    internal static bool IsNonDefaultMember(ISymbol member, INamedTypeSymbol? containingType, bool globalNonDefault)
    {
        var type = member switch
        {
            IPropertySymbol p => p.Type,
            IFieldSymbol f => f.Type,
            _ => null
        };
        if (!IsImmutableArrayType(type))
        {
            return false;
        }

        if (globalNonDefault || HasAttribute(member, NonDefaultAttr))
        {
            return true;
        }

        // Positional record parameters place [NonDefault] on the primary constructor parameter
        // (unless `[property: NonDefault]` was written explicitly).
        if (containingType is not null)
        {
            foreach (var ctor in containingType.InstanceConstructors)
            {
                foreach (var p in ctor.Parameters)
                {
                    if (string.Equals(p.Name, member.Name, StringComparison.OrdinalIgnoreCase) &&
                        HasAttribute(p, NonDefaultAttr))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    internal static BigInteger ConvertToBigInteger(object value) => value switch
    {
        sbyte v => new BigInteger(v),
        byte v => new BigInteger(v),
        short v => new BigInteger(v),
        ushort v => new BigInteger(v),
        char v => new BigInteger(v),
        int v => new BigInteger(v),
        uint v => new BigInteger(v),
        long v => new BigInteger(v),
        ulong v => new BigInteger(v),
        IntPtr v => new BigInteger((long)v),
        UIntPtr v => new BigInteger((ulong)v),
        _ => new BigInteger(Convert.ToInt64(value, CultureInfo.InvariantCulture))
    };

    /// <summary>
    /// Whether the <see langword="default"/> of <paramref name="symbol"/>, which stores a <paramref name="type"/>, may break
    /// a fact code assumes of what it reads there.
    /// </summary>
    internal static bool DefaultMayBreakAFact(ISymbol symbol, ITypeSymbol type, CageEntrySettings settings)
    {
        var declared = symbol switch
        {
            IFieldSymbol field => field.OriginalDefinition.Type,
            IPropertySymbol property => property.OriginalDefinition.Type,
            _ => type,
        };
        return IsNonNull(type, declared) ||
               IsNonDefaultMember(symbol, symbol.ContainingType, settings.NonDefaultArrays) ||
               IsNonDefaultable(type, settings);
    }
}
