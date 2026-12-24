using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

// #349: a conversion of a tuple converts each element on its own, and a deconstruction converts each part to the type of
// its target. C# shows no operation for these conversions: `(W, int) u = pair;` is one Conversion of the tuple, and
// `(W a, int b) = pair;` is a deconstruction whose parts are converted where they are stored. Each element's conversion
// can run a user-defined operator, or narrow a number (which wraps, or throws in a checked context). Relabelling the
// element's value as the target type (what a conversion of a tuple did before) skips all of that. Here each element is
// converted as C# classifies it: a user-defined operator is lowered as a call of it (its precondition is checked, an
// operator that is not [Verifiable] is refused), a number is converted with its checks, and anything else is refused.
internal sealed partial class CfgSsaLowerer
{
    /// <summary>Where an element is converted: the syntax that makes the conversion, and whether it is in a checked context.</summary>
    private readonly record struct ElementConversionSite(SyntaxNode Syntax, bool IsChecked)
    {
        public Location Location => Syntax.GetLocation();
    }

    /// <summary>
    /// True when <paramref name="conv"/> converts a tuple whose elements go through a user-defined conversion that the
    /// operation does not name (#349). Such a conversion is lowered, never stepped over: the element's operator runs.
    /// </summary>
    private bool RunsElementConversion(IConversionOperation conv) =>
        !conv.Conversion.IsUserDefined && ExecutedCalls.ElementConversions(_compilation, conv.Operand.Type, conv.Type).Any();

    /// <summary>
    /// A conversion of a tuple, or of a <c>Nullable</c> of one, that converts its elements (#349): <c>(W, int) u = pair</c>,
    /// <c>((byte, int))pair</c>. False when <paramref name="conv"/> is not one, or converts nothing (only names differ).
    /// </summary>
    private bool TryLowerTupleConversion(IConversionOperation conv, SmtTypedTerm inner, string gamma, bool emitObligations, int inlineDepth,
        out SmtTypedTerm result)
    {
        result = default!;
        if (conv.Conversion.IsUserDefined || ExecutedCalls.TupleOf(conv.Operand.Type) is null || ExecutedCalls.TupleOf(conv.Type) is null)
        {
            return false;
        }

        var conversion = conv.GetConversion();
        if (conversion.IsIdentity)
        {
            return false;
        }

        result = ConvertPart(inner, conv.Type!, conversion, new ElementConversionSite(conv.Syntax, IsConversionChecked(conv, _compilation)), gamma, emitObligations, inlineDepth);
        return true;
    }

    /// <summary>
    /// <paramref name="value"/> converted to <paramref name="target"/> by <paramref name="conversion"/>, as C# converts an element
    /// of a tuple or a deconstructed part. Refuses (<see cref="ContractLoweringException"/>) a conversion it does not model.
    /// </summary>
    private SmtTypedTerm ConvertPart(SmtTypedTerm value, ITypeSymbol target, Conversion conversion, ElementConversionSite site, string gamma,
        bool emitObligations, int inlineDepth)
    {
        if (conversion.IsIdentity)
        {
            // Only the element names differ (or nothing does).
            return _translator.ConvertTo(value, target);
        }

        if (conversion.IsUserDefined)
        {
            return ConvertPartWithOperator(value, target, conversion, site, gamma, emitObligations, inlineDepth);
        }

        if (conversion.IsTupleConversion || conversion.IsTupleLiteralConversion)
        {
            return ConvertTupleElements(value, target, site, gamma, emitObligations, inlineDepth);
        }

        if (conversion.IsNullable)
        {
            return WrapPartInNullable(value, target, conversion, site, gamma, emitObligations, inlineDepth);
        }

        if (conversion.IsNumeric || conversion.IsEnumeration)
        {
            return ConvertNumericPart(value, target, conversion, site, gamma);
        }

        if (conversion.IsImplicit && (conversion.IsReference || conversion.IsBoxing))
        {
            // Converted up: the value and its runtime type stay (as for such a conversion written on its own).
            return _translator.ConvertTo(value, target);
        }

        throw RefusedPart(value.Type, target, site, "is not modelled");
    }

    /// <summary>Each element of the tuple <paramref name="value"/> converted to the type of the same element of <paramref name="target"/>.</summary>
    private SmtTypedTerm ConvertTupleElements(SmtTypedTerm value, ITypeSymbol target, ElementConversionSite site, string gamma, bool emitObligations, int inlineDepth)
    {
        if (TupleWithParts(value.Type) is not var (fromTuple, fromComposite) || TupleWithParts(target) is not var (toTuple, toComposite) ||
            fromComposite.Fields.Count != toComposite.Fields.Count)
        {
            throw RefusedPart(value.Type, target, site, "is not modelled");
        }

        if (toComposite.Fields.Count == 0)
        {
            return new SmtTypedTerm(toComposite.ConstructorName, target);
        }

        var elements = new string[toComposite.Fields.Count];
        for (var i = 0; i < elements.Length; i++)
        {
            var from = fromComposite.Fields[i];
            var element = new SmtTypedTerm($"({from.AccessorName} {value.Term})", fromTuple.TupleElements[i].Type);
            var elementTarget = toTuple.TupleElements[i].Type;
            var elementConversion = ((CSharpCompilation)_compilation).ClassifyConversion(element.Type, elementTarget);
            elements[i] = _translator.ConvertTo(ConvertPart(element, elementTarget, elementConversion, site, gamma, emitObligations, inlineDepth), toComposite.Fields[i].Type).Term;
        }

        return new SmtTypedTerm($"({toComposite.ConstructorName} {string.Join(" ", elements)})", target);
    }

    /// <summary>The tuple type <paramref name="type"/> and its model, with one field for each element; null when it is not one.</summary>
    private (INamedTypeSymbol Tuple, SmtCompositeInfo Composite)? TupleWithParts(ITypeSymbol type) =>
        type is INamedTypeSymbol { IsTupleType: true } tuple && _types.TryGetComposite(tuple, out var composite) &&
        composite!.Fields.Count == tuple.TupleElements.Length
            ? (tuple, composite)
            : null;

    /// <summary>The goals of <see cref="CheckNonNullHandOff"/> for an element handed to an operator, which is no operation of its own (#426).</summary>
    private void CheckElementHandOff(SmtTypedTerm value, IParameterSymbol parameter, Location location, string gamma, bool emitObligations)
    {
        if (!ChecksThrowingOperations(emitObligations) || ArgumentTarget(parameter) is not { } target)
        {
            return;
        }

        CheckNestedNonNull(value, value.Type, target.Type, gamma, location, target, depth: 0);
        // As for a part of a value: one whose type says it is not null is not asked again.
        if (value.Type.NullableAnnotation != NullableAnnotation.NotAnnotated && NonNullGoal(value, target.Type, () => true) is { } goal)
        {
            EmitNonNullGoal(goal, gamma, location, target);
        }
    }

    /// <summary>
    /// A user-defined conversion of an element: a call of its operator (<see cref="TryLowerUserOperator"/>, which refuses one
    /// that is not <c>[Verifiable]</c> and checks its precondition), or the generator's widening of a <c>[TypeAlias]</c> or
    /// <c>[Refined]</c> value to its underlying value. In a checked context C# runs the <see langword="checked"/> form of an explicit
    /// operator when the type declares one.
    /// </summary>
    private SmtTypedTerm ConvertPartWithOperator(SmtTypedTerm value, ITypeSymbol target, Conversion conversion, ElementConversionSite site, string gamma,
        bool emitObligations, int inlineDepth)
    {
        if (conversion.MethodSymbol is not { Parameters.Length: 1 } method ||
            !SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, value.Type) || !SymbolEqualityComparer.Default.Equals(method.ReturnType, target))
        {
            // A lifted operator (on Nullable values), or one with a conversion before or after it (its parameter or its
            // result is not of the element's type).
            throw RefusedPart(value.Type, target, site, "runs a user-defined conversion together with another conversion, which is not modelled");
        }

        if (site.IsChecked && ExecutedCalls.CheckedForm(method) is { } checkedForm)
        {
            method = checkedForm;
        }

        if (IsGeneratedConstrainedOperator(method))
        {
            return _translator.ConvertTo(value, target);
        }

        CheckElementHandOff(value, method.Parameters[0], site.Location, gamma, emitObligations);
        if (TryLowerUserOperator(method, [value], gamma, site.Location, emitObligations, inlineDepth, out var converted))
        {
            return converted;
        }

        throw RefusedPart(value.Type, target, site, $"runs the operator '{method.ContainingType?.Name}.{method.Name}', which is not modelled there");
    }

    /// <summary>A value put in a <c>Nullable</c> (a number widened into a <c>Nullable</c> of a wider type): its own conversion, then the wrapping. A conversion from a <c>Nullable</c> is refused.</summary>
    private SmtTypedTerm WrapPartInNullable(SmtTypedTerm value, ITypeSymbol target, Conversion conversion, ElementConversionSite site, string gamma,
        bool emitObligations, int inlineDepth)
    {
        if (!conversion.IsImplicit || _types.TryGetNullableInfo(value.Type, out _, out _, out _) ||
            !_types.TryGetNullableInfo(target, out _, out var id, out var payloadType) || payloadType is null)
        {
            throw RefusedPart(value.Type, target, site, "converts a Nullable value, which is not modelled");
        }

        var payloadConversion = ((CSharpCompilation)_compilation).ClassifyConversion(value.Type, payloadType);
        var payload = ConvertPart(value, payloadType, payloadConversion, site, gamma, emitObligations, inlineDepth);
        return new SmtTypedTerm(FormattableString.Invariant($"(opt-some-{id} {payload.Term})"), target);
    }

    /// <summary>
    /// A number converted as an element: between integer and enum types with C#'s checks (<see cref="TryLowerIntegralOrEnumConversion"/>:
    /// an overflow goal in a checked context, the wrap otherwise), and an integer widened to a floating-point type or to
    /// <see langword="decimal"/>. Any other conversion of a number in a tuple (from <see langword="decimal"/>, <see langword="double"/> or
    /// <see langword="float"/>, or of <see langword="nint"/>) is refused.
    /// </summary>
    private SmtTypedTerm ConvertNumericPart(SmtTypedTerm value, ITypeSymbol target, Conversion conversion, ElementConversionSite site, string gamma)
    {
        if (InvolvesNativeInteger(value.Type, target) ||
            !TryGetIntegralBounds(value.Type, out _, out _, out _, out _))
        {
            throw RefusedPart(value.Type, target, site, "converts a number that is not an integer, which is not modelled in a tuple");
        }

        if (TryGetIntegralBounds(target, out _, out _, out _, out _))
        {
            if (TryLowerIntegralOrEnumConversion(value, target, site.IsChecked, gamma, site.Location, out var integral))
            {
                return integral;
            }

            // A widening that keeps every value.
            return TryWidenIntToBitVec(value, target, out var widened) ? widened : _translator.ConvertTo(value, target);
        }

        if (conversion.IsImplicit && TryLowerIntegralToFloat(value, target, out var toFloat))
        {
            return toFloat;
        }

        if (conversion.IsImplicit && target.SpecialType == SpecialType.System_Decimal)
        {
            var toDecimal = _translator.ConvertTo(value, target);
            RecordConvertedIntegerShape(toDecimal.Term, value.Type);
            return toDecimal;
        }

        throw RefusedPart(value.Type, target, site, "is not modelled in a tuple");
    }

    private static ContractLoweringException RefusedPart(ITypeSymbol from, ITypeSymbol to, ElementConversionSite site, string what) =>
        new($"The conversion from '{Shown(from)}' to '{Shown(to)}' inside '{site.Syntax}' {what}. Convert the element on its own, " +
            "outside the tuple or the deconstruction (for example build the tuple from converted values).");
}
