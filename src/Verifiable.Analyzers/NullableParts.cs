using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;

namespace Verifiable.Analyzers;

/// <summary>
/// A value whose type allows null in a part where the type it goes to does not (a <c>Box&lt;Square?&gt;</c> as a
/// <c>Box&lt;Square&gt;</c>): C# only warns, the value is the same, and the code that reads it takes the part as not null
/// (#417). The value itself being null is not asked here: that is the entry fact of the parameter.
/// </summary>
internal static class NullableParts
{
    /// <summary>How deep two types are compared; a type deeper than this that still differs counts as differing.</summary>
    private const int MaxDepth = 16;

    /// <summary>Whether a type has a part it says is not null: nothing else is asked about a value's parts.</summary>
    internal static bool Claims(ITypeSymbol type, int depth)
    {
        var parts = type switch
        {
            IArrayTypeSymbol array => [array.ElementType],
            INamedTypeSymbol { IsTupleType: true } tuple => tuple.TupleElements.Select(e => e.Type),
            INamedTypeSymbol named => named.TypeArguments.Where((_, i) => Stores(named, i)).Concat(AroundArguments(named)),
            _ => Enumerable.Empty<ITypeSymbol>(),
        };
        return depth < MaxDepth && parts.Any(p => CageEntryContract.IsNonNull(p, p) || Claims(p, depth + 1));
    }

    /// <summary>The type arguments of the types <paramref name="type"/> is nested in that a value of it may hold (#364).</summary>
    private static IEnumerable<ITypeSymbol> AroundArguments(INamedTypeSymbol type)
    {
        for (var outer = type.ContainingType; outer is not null; outer = outer.ContainingType)
        {
            for (var i = 0; i < outer.TypeArguments.Length; i++)
            {
                if (Holds(type, outer.OriginalDefinition.TypeParameters[i]))
                {
                    yield return outer.TypeArguments[i];
                }
            }
        }
    }

    /// <summary>
    /// The type <paramref name="parameter"/> is taken as, whatever a call fills its type parameters with (#364).
    /// </summary>
    internal static ITypeSymbol Taken(IParameterSymbol parameter, Compilation compilation)
    {
        var declared = parameter.OriginalDefinition.Type;
        return declared.NullableAnnotation != NullableAnnotation.None && SmtTypeSystem.MentionsTypeParameter(declared)
            ? Stated(parameter.Type, compilation)
            : parameter.Type;
    }

    /// <summary>
    /// <paramref name="seen"/>, a type a call fills into a signature written with nullable annotations on, with each
    /// reference that C# knows nothing about (given where they are off) taken as the signature takes it: not null (#364).
    /// </summary>
    internal static ITypeSymbol Stated(ITypeSymbol seen, Compilation compilation, int depth = 0)
    {
        ITypeSymbol Part(ITypeSymbol part) => Stated(part, compilation, depth + 1);
        var stated = seen switch
        {
            _ when depth >= MaxDepth => seen,
            IArrayTypeSymbol array => compilation.CreateArrayTypeSymbol(Part(array.ElementType), array.Rank, Part(array.ElementType).NullableAnnotation),
            // A tuple of one element (`ValueTuple<T>`) cannot be made as a tuple: it is a generic type like any other.
            INamedTypeSymbol { IsTupleType: true, TupleElements.Length: > 1 } tuple =>
                compilation.CreateTupleTypeSymbol([.. tuple.TupleElements.Select(e => Part(e.Type))],
                    elementNullableAnnotations: [.. tuple.TupleElements.Select(e => Part(e.Type).NullableAnnotation)]),
            INamedTypeSymbol { TypeArguments.Length: > 0 } named => named.ConstructedFrom.Construct(
                [.. named.TypeArguments.Select(Part)], [.. named.TypeArguments.Select(a => Part(a).NullableAnnotation)]),
            _ => seen,
        };
        return stated.WithNullableAnnotation(
            !seen.IsValueType && seen.NullableAnnotation == NullableAnnotation.None ? NullableAnnotation.NotAnnotated : seen.NullableAnnotation);
    }

    /// <summary>
    /// Whether a value of <paramref name="type"/> may hold its type argument at <paramref name="index"/>. The <c>Error</c>
    /// of a <c>Result</c> is never assumed on entry, and a struct or sealed class declared in source holds only what its
    /// fields and events name. Of any other type it is not known.
    /// </summary>
    private static bool Stores(INamedTypeSymbol type, int index)
    {
        if (CageEntryContract.IsResult(type))
        {
            return index == 0;
        }

        var definition = type.OriginalDefinition;
        if (!definition.IsValueType && !(definition.TypeKind == TypeKind.Class && definition.IsSealed))
        {
            return true;
        }

        return Holds(definition, definition.TypeParameters[index]);
    }

    /// <summary>
    /// Whether a value of <paramref name="type"/> may hold one of <paramref name="parameter"/>, its own or a containing
    /// type's: an enum holds none, and of a type that is not sealed or not declared in source it is not known.
    /// </summary>
    private static bool Holds(INamedTypeSymbol type, ITypeParameterSymbol parameter)
    {
        var definition = type.OriginalDefinition;
        if (definition.TypeKind == TypeKind.Enum)
        {
            return false;
        }

        if (!definition.IsValueType && !(definition.TypeKind == TypeKind.Class && definition.IsSealed))
        {
            return true;
        }

        for (var t = definition; t is not (null or { SpecialType: SpecialType.System_Object or SpecialType.System_ValueType }); t = t.BaseType)
        {
            if (t.DeclaringSyntaxReferences.IsEmpty || t.GetMembers().Any(m => StorageType(m) is { } stored && CfgSsaLowerer.Mentions(stored, parameter)))
            {
                return true;
            }
        }

        return false;
    }

    private static ITypeSymbol? StorageType(ISymbol member) => member switch
    {
        IFieldSymbol { IsStatic: false } field => field.Type,
        IEventSymbol { IsStatic: false } raised => raised.Type,
        _ => null,
    };

    /// <summary>Whether a part of <paramref name="source"/> may be null where the same part of <paramref name="target"/> may not.</summary>
    internal static bool PartsAllowMore(ITypeSymbol source, ITypeSymbol target, int depth)
    {
        if (SymbolEqualityComparer.IncludeNullability.Equals(source, target))
        {
            return false;
        }

        if (target is IArrayTypeSymbol array)
        {
            return source is IArrayTypeSymbol from && PartAllowsMore(from.ElementType, array.ElementType, depth);
        }

        if (target is not INamedTypeSymbol named)
        {
            return false;
        }

        if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T &&
            source.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T)
        {
            return PartsAllowMore(source, named.TypeArguments[0], depth);
        }

        return As(source, named) is { } view && ArgumentsAllowMore(view, named, depth);
    }

    /// <summary><paramref name="source"/> seen as the type <paramref name="target"/> is made from: itself, a base type or an interface.</summary>
    private static INamedTypeSymbol? As(ITypeSymbol source, INamedTypeSymbol target)
    {
        bool Matches(INamedTypeSymbol t) => SymbolEqualityComparer.Default.Equals(t.OriginalDefinition, target.OriginalDefinition);
        for (var t = source as INamedTypeSymbol; t is not null; t = t.BaseType)
        {
            if (Matches(t))
            {
                return t;
            }
        }

        return source.AllInterfaces.FirstOrDefault(Matches);
    }

    private static bool ArgumentsAllowMore(INamedTypeSymbol source, INamedTypeSymbol target, int depth, bool around = false)
    {
        if (target.IsTupleType)
        {
            return source.TupleElements.Length == target.TupleElements.Length &&
                   source.TupleElements.Zip(target.TupleElements, (s, t) => (s, t)).Any(p => PartAllowsMore(p.s.Type, p.t.Type, depth));
        }

        for (var i = 0; i < target.TypeArguments.Length; i++)
        {
            // A contravariant argument is what the value takes in, not what is read out of it.
            if (target.OriginalDefinition.TypeParameters[i].Variance != VarianceKind.In && (around || Stores(target, i)) &&
                PartAllowsMore(source.TypeArguments[i], target.TypeArguments[i], depth))
            {
                return true;
            }
        }

        return target.ContainingType is { } outer && source.ContainingType is { } from && ArgumentsAllowMore(from, outer, depth, around: true);
    }

    private static bool PartAllowsMore(ITypeSymbol source, ITypeSymbol target, int depth) =>
        (source.NullableAnnotation == NullableAnnotation.Annotated && CageEntryContract.IsNonNull(target, target)) ||
        (depth >= MaxDepth
            ? !SymbolEqualityComparer.IncludeNullability.Equals(source, target)
            : PartsAllowMore(source, target, depth + 1));
}
