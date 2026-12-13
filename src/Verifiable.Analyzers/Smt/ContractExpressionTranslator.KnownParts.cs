using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers.Smt;

// #268, #342: the type of a term is the record of which of the value's parts (a type argument, a tuple element, an
// array's element, the payload of a Nullable<T>, at any depth) are known not to be null. The code that reads the value
// assumes each part its type says is not null is not (EmitTypeAssumptions, the reads of fields and items), and the check
// where it is handed on (CfgSsaLowerer.CheckNestedNonNull) sets goals only for the parts the term's type does not already
// say are not null. So a term's type must never say more than was proved.
//
// Every place that gives a term a type other than the one it was made with goes through this file: a conversion or an
// upcast (PartsAsKnown), and the places where values meet, where branches join or a loop carries a variable round
// (PartsKnownOfAll). A shape these cannot follow is refused (VER101) wherever the new type would say a part is not null
// that the value's own type does not; it is never taken on trust.
internal sealed partial class ContractExpressionTranslator
{
    /// <summary>
    /// <paramref name="target"/>, but with each part that <paramref name="source"/> does not say is not null taken as
    /// <paramref name="source"/> has it. A value converted to a type that differs only in the annotations of its parts (an
    /// <c>ImmutableList&lt;Square&gt;</c> from code where annotations are off, or an <c>ImmutableList&lt;Square?&gt;</c>
    /// under <c>!</c>, stored in an <c>ImmutableList&lt;Square&gt;</c>), or seen as its base class or an interface it
    /// implements (a <c>Derived&lt;Square?&gt;</c> as a <c>Base&lt;Square&gt;</c>), still holds its parts as they are: so a
    /// part is not null by its type only where the type it was made with says so. Where it goes to a member, a parameter or
    /// a return, the goals of <c>CheckNestedNonNull</c> prove each such part. A pair of types whose parts are not followed
    /// is refused when the target says more (<see cref="CfgSsaLowerer.PartsAskMore"/>).
    /// </summary>
    public ITypeSymbol PartsAsKnown(ITypeSymbol source, ITypeSymbol target, int depth = 0) =>
        TryPartsAsKnown(source, target, depth) ?? throw new ContractLoweringException(
            $"A '{source.ToDisplayString()}' is used as a '{target.ToDisplayString()}', whose parts are not null where the other's may be, and the parts of such a value are not followed (nested more than {CfgSsaLowerer.MaxTypeArgumentDepth.ToString(CultureInfo.InvariantCulture)} levels deep, or of a kind of type this does not match up), so the conversion is refused rather than taken on trust. Fix: Build the value with the non-nullable type from the start, so there is nothing to convert, or keep the nullable type.");

    /// <summary>
    /// <paramref name="member"/>, bound by the compiler on the static type of a receiver, as a member of the type the
    /// receiver's value has (#347): its containing type's arguments are <see cref="PartsAsKnown"/> of the receiver's type
    /// as that type. A member of a generic type read on a <c>GBox&lt;Box&lt;Square?&gt;&gt;</c> stored in a
    /// <c>GBox&lt;Box&lt;Square&gt;&gt;</c> returns a <c>Box&lt;Square?&gt;</c>, so its result, its body and its contract
    /// are expanded with the parts the value has, never with the static type's. The member itself where the receiver's
    /// type says as much as the member's containing type, or the member is static or of a type with no type arguments.
    /// </summary>
    public TMember MemberAsKnownOn<TMember>(TMember member, ITypeSymbol receiverType)
        where TMember : class, ISymbol
    {
        if (member.IsStatic || member.ContainingType is not { } containing || CfgSsaLowerer.AllTypeArguments(containing).IsEmpty)
        {
            return member;
        }

        if (PartsAsKnown(receiverType, containing) is not INamedTypeSymbol known || SymbolEqualityComparer.IncludeNullability.Equals(known, containing))
        {
            return member;
        }

        var definition = member.OriginalDefinition;
        var onKnown = known.GetMembers(member.Name).FirstOrDefault(m => SymbolEqualityComparer.Default.Equals(m.OriginalDefinition, definition)) ??
            throw new ContractLoweringException(
                $"'{containing.Name}.{member.Name}' is read on a '{receiverType.ToDisplayString()}', whose parts may be null where '{containing.ToDisplayString()}' says they are not, and the member is not found on '{known.ToDisplayString()}', so the read is refused rather than taking the parts on trust. Fix: Keep the nullable type for the receiver.");
        if (onKnown is IMethodSymbol { IsGenericMethod: true } generic && member is IMethodSymbol constructed)
        {
            onKnown = generic.Construct(constructed.TypeArguments, constructed.TypeArgumentNullableAnnotations);
        }

        return (TMember)onKnown;
    }

    /// <summary>
    /// The type of a value that is any one of values of <paramref name="types"/> (where branches meet, or what a loop
    /// carries round): each part is not null only where every one of them says so. Refused (VER101) when the types are of
    /// shapes whose parts are not followed and none of them says no more than all the others.
    /// </summary>
    public ITypeSymbol PartsKnownOfAll(IReadOnlyList<ITypeSymbol> types)
    {
        var met = types[0];
        for (var i = 1; i < types.Count; i++)
        {
            var other = types[i];
            met = TryPartsAsKnown(other, met, 0) ??
                  (CfgSsaLowerer.PartsAskMore(met, other, 0)
                      ? throw new ContractLoweringException(
                          $"Values of '{met.ToDisplayString()}' and '{other.ToDisplayString()}' meet here (where branches join, or round a loop), and each says a part is not null that the other does not; the parts of such values are not matched up, so the code is refused rather than taking either on trust. Fix: Give the variable the nullable type, or build every value it holds with the non-nullable type.")
                      : other);
        }

        return met;
    }

    /// <summary><see cref="PartsAsKnown"/>, or null where the parts are not followed and the target says more than the source.</summary>
    private ITypeSymbol? TryPartsAsKnown(ITypeSymbol source, ITypeSymbol target, int depth)
    {
        if (SymbolEqualityComparer.IncludeNullability.Equals(source, target) || !CfgSsaLowerer.PartsAskMore(source, target, 0))
        {
            return target;
        }

        // Past this depth the parts are not followed (#319).
        if (depth > CfgSsaLowerer.MaxTypeArgumentDepth)
        {
            return null;
        }

        var sourcePayload = NullablePayload(source);
        var targetPayload = NullablePayload(target);
        if (targetPayload is not null && target is INamedTypeSymbol targetNullable)
        {
            // A value of `S` or `S?` as a `T?` (a struct `T`): the payload has the parts of the value.
            return TryPartAsKnown(sourcePayload ?? source, targetPayload, depth) is { } payload
                ? Rebuild(targetNullable, [payload])
                : null;
        }

        if (sourcePayload is not null)
        {
            // An `S?` seen as its payload (`(S)n`) has the payload's parts.
            return TryPartsAsKnown(sourcePayload, target, depth + 1);
        }

        switch (source, target)
        {
            case (IArrayTypeSymbol sourceArray, IArrayTypeSymbol targetArray):
                if (TryPartAsKnown(sourceArray.ElementType, targetArray.ElementType, depth) is not { } element)
                {
                    return null;
                }

                return _compilation.CreateArrayTypeSymbol(element, targetArray.Rank, element.NullableAnnotation).WithNullableAnnotation(target.NullableAnnotation);
            case (INamedTypeSymbol { IsTupleType: true } sourceTuple, INamedTypeSymbol { IsTupleType: true } targetTuple)
                when sourceTuple.TupleElements.Length == targetTuple.TupleElements.Length:
                var elements = new List<ITypeSymbol>(targetTuple.TupleElements.Length);
                for (var i = 0; i < targetTuple.TupleElements.Length; i++)
                {
                    if (TryPartAsKnown(sourceTuple.TupleElements[i].Type, targetTuple.TupleElements[i].Type, depth) is not { } tupleElement)
                    {
                        return null;
                    }

                    elements.Add(tupleElement);
                }

                return _compilation.CreateTupleTypeSymbol(
                    [.. elements],
                    targetTuple.TupleElements.Select(e => e.IsExplicitlyNamedTupleElement ? e.Name : null).ToImmutableArray(),
                    elementNullableAnnotations: elements.Select(e => e.NullableAnnotation).ToImmutableArray()).WithNullableAnnotation(target.NullableAnnotation);
            case (_, INamedTypeSymbol { IsTupleType: false } targetNamed):
                return TryArgumentsAsKnown(source, targetNamed, depth);
            default:
                return null;
        }
    }

    /// <summary>
    /// A generic <paramref name="target"/> (also one nested in a generic type) with the type arguments that
    /// <paramref name="source"/> has as that type (its own, or those of the base class or interface it derives from or
    /// implements), each as <see cref="TryPartAsKnown"/> takes it; null when it has none.
    /// </summary>
    private INamedTypeSymbol? TryArgumentsAsKnown(ITypeSymbol source, INamedTypeSymbol target, int depth)
    {
        var targetArguments = CfgSsaLowerer.AllTypeArguments(target);
        var sourceArguments = CfgSsaLowerer.SourceTypeArguments(source, target.OriginalDefinition);
        if (targetArguments.IsEmpty || sourceArguments.IsDefault || sourceArguments.Length != targetArguments.Length)
        {
            return null;
        }

        var arguments = new ITypeSymbol[targetArguments.Length];
        for (var i = 0; i < arguments.Length; i++)
        {
            if (TryPartAsKnown(sourceArguments[i], targetArguments[i], depth) is not { } argument)
            {
                return null;
            }

            arguments[i] = argument;
        }

        return Rebuild(target, [.. arguments]);
    }

    /// <summary>A part of <see cref="TryPartsAsKnown"/>: the target's, unless the target says it is not null and the source does not.</summary>
    private ITypeSymbol? TryPartAsKnown(ITypeSymbol source, ITypeSymbol target, int depth)
    {
        if (TryPartsAsKnown(source, target, depth + 1) is not { } inner)
        {
            return null;
        }

        return !inner.IsValueType && inner.NullableAnnotation == NullableAnnotation.NotAnnotated && source.NullableAnnotation != NullableAnnotation.NotAnnotated
            ? inner.WithNullableAnnotation(source.NullableAnnotation)
            : inner;
    }

    /// <summary>
    /// <paramref name="target"/>'s generic type made with <paramref name="arguments"/>, the type arguments of it and of the
    /// types it is nested in (outermost first, as <see cref="CfgSsaLowerer.AllTypeArguments"/> lists them).
    /// </summary>
    private static INamedTypeSymbol Rebuild(INamedTypeSymbol target, ImmutableArray<ITypeSymbol> arguments)
    {
        var chain = new List<INamedTypeSymbol>();
        for (var t = target; t is not null; t = t.ContainingType)
        {
            chain.Insert(0, t);
        }

        INamedTypeSymbol? built = null;
        var next = 0;
        foreach (var level in chain)
        {
            var definition = built is null
                ? level.OriginalDefinition
                : built.GetTypeMembers(level.Name, level.Arity).First(m => SymbolEqualityComparer.Default.Equals(m.OriginalDefinition, level.OriginalDefinition));
            if (level.Arity > 0)
            {
                var own = arguments.Slice(next, level.Arity);
                next += level.Arity;
                built = definition.Construct(own, own.Select(a => a.NullableAnnotation).ToImmutableArray());
            }
            else
            {
                built = definition;
            }
        }

        return (INamedTypeSymbol)built!.WithNullableAnnotation(target.NullableAnnotation);
    }

    private static ITypeSymbol? NullablePayload(ITypeSymbol type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments.Length: 1 } nullable ? nullable.TypeArguments[0] : null;
}
