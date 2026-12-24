using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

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

    /// <summary>
    /// The first type under <paramref name="value"/>'s conversions (not a user-defined one, which is a call) whose parts
    /// allow null where <paramref name="target"/>'s do not, or null.
    /// </summary>
    internal static ITypeSymbol? Widening(IOperation value, ITypeSymbol target)
    {
        var op = value;
        while (true)
        {
            if (op.Type is { } type && PartsAllowMore(type, target, 0))
            {
                return type;
            }

            switch (op)
            {
                case IConversionOperation { Conversion.IsUserDefined: false } conversion:
                    op = conversion.Operand;
                    break;
                case IParenthesizedOperation parenthesized:
                    op = parenthesized.Operand;
                    break;
                default:
                    return null;
            }
        }
    }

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

    private static bool ArgumentsAllowMore(INamedTypeSymbol source, INamedTypeSymbol target, int depth)
    {
        if (target.IsTupleType)
        {
            return source.TupleElements.Length == target.TupleElements.Length &&
                   source.TupleElements.Zip(target.TupleElements, (s, t) => (s, t)).Any(p => PartAllowsMore(p.s.Type, p.t.Type, depth));
        }

        for (var i = 0; i < target.TypeArguments.Length; i++)
        {
            // A contravariant argument is what the value takes in, not what is read out of it.
            if (target.OriginalDefinition.TypeParameters[i].Variance != VarianceKind.In &&
                PartAllowsMore(source.TypeArguments[i], target.TypeArguments[i], depth))
            {
                return true;
            }
        }

        return target.ContainingType is { } outer && source.ContainingType is { } from && ArgumentsAllowMore(from, outer, depth);
    }

    private static bool PartAllowsMore(ITypeSymbol source, ITypeSymbol target, int depth) =>
        (source.NullableAnnotation == NullableAnnotation.Annotated && CageEntryContract.IsNonNull(target, target)) ||
        (depth >= MaxDepth
            ? !SymbolEqualityComparer.IncludeNullability.Equals(source, target)
            : PartsAllowMore(source, target, depth + 1));
}
