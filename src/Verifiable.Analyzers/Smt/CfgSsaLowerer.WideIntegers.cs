using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Bcl;

namespace Verifiable.Analyzers.Smt;

// Int128 and UInt128 (#194). Their values are Ints in [-2^127, 2^127 - 1] and [0, 2^128 - 1], like uint and ulong; the C#
// operators on them are library methods (op_Addition, op_CheckedAddition, op_Explicit, ...), so each one is a manifest
// member of BclModel.WideInteger, lowered here. A member of either type that the manifest does not list is refused (VER101),
// whatever path it came by. What the runtimes do was checked on .NET 8, 9, 10 and 11 (see docs/trusted-core.md):
// - + - * ++ -- and unary - wrap modulo 2^128; their checked forms throw OverflowException;
// - / and % throw for a zero divisor (DivideByZeroException; .NET 8 throws ArgumentOutOfRangeException or
//   IndexOutOfRangeException when the dividend is 2^64 or more), and Int128.MinValue / -1 and % -1 throw OverflowException,
//   checked or not;
// - an explicit conversion to a narrower integer keeps the low bits; the checked one throws when the value does not fit
//   (to and from nint and nuint at each width of the process, see CfgSsaLowerer.NativeIntegers.cs);
// - (Int128)d and (UInt128)d of a double (or float) truncate and saturate: NaN is 0, a value below the range the minimum,
//   one above it the maximum; checked, they throw for NaN and for d outside [-2^127, 2^127) or [0, 2^128) (so -0.5 throws
//   for UInt128, -0.0 does not);
// - (double)x is x rounded to nearest, except that .NET 8 and 9 round some values of size [2^88, 2^104) wrongly (a bug
//   fixed in .NET 10), so there the value is only known to be a finite non-zero double of x's sign within 2^77 of x;
//   (float)x is (float)(double)x, rounded twice, on every runtime;
// - (decimal)x throws OverflowException beyond decimal.MaxValue in size; (Int128)m and (UInt128)m truncate, and
//   (UInt128)m throws for m <= -1.

/// <summary>Recognises <c>System.Int128</c> and <c>System.UInt128</c>.</summary>
internal static class WideIntegers
{
    internal static readonly BigInteger Int128Min = -(BigInteger.One << 127);
    internal static readonly BigInteger Int128Max = (BigInteger.One << 127) - 1;
    internal static readonly BigInteger UInt128Max = (BigInteger.One << 128) - 1;

    /// <summary>Whether <paramref name="type"/> is the framework's <c>Int128</c> (<paramref name="signed"/>) or <c>UInt128</c>.</summary>
    internal static bool Is(ITypeSymbol? type, out bool signed)
    {
        signed = false;
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Struct, Arity: 0, Name: "Int128" or "UInt128" } named ||
            named.ContainingType is not null ||
            named.ContainingNamespace is not { Name: "System", ContainingNamespace.IsGlobalNamespace: true } ||
            !Verifiable.Shared.CheckedCodeRules.IsFramework(named))
        {
            return false;
        }

        signed = named.Name == "Int128";
        return true;
    }

    internal static bool Is(ITypeSymbol? type) => Is(type, out _);

    /// <summary>The bounds of <c>Int128</c> or <c>UInt128</c>.</summary>
    internal static (BigInteger Min, BigInteger Max) Bounds(bool signed) => signed ? (Int128Min, Int128Max) : (BigInteger.Zero, UInt128Max);
}

internal sealed partial class CfgSsaLowerer
{
    /// <summary>
    /// The operators of <c>Int128</c> and <c>UInt128</c> (and the conversions they declare), found by the operator method of a
    /// binary, unary, increment, compound assignment or conversion operation. False when <paramref name="op"/> is not a member
    /// of either type, or is one of the conversions to and from <c>Half</c>, which keep the path of that type. A member the
    /// manifest does not list is refused.
    /// </summary>
    private bool TryLowerWideIntegerOperator(IMethodSymbol? op, IReadOnlyList<SmtTypedTerm> args, IOperation operation, string gamma, bool emitObligations,
        out SmtTypedTerm result)
    {
        result = default!;
        if (op is null || !WideIntegers.Is(op.ContainingType) || op.MethodKind is not (MethodKind.UserDefinedOperator or MethodKind.Conversion or MethodKind.BuiltinOperator))
        {
            return false;
        }

        if (op.MethodKind == MethodKind.Conversion &&
            (op.Parameters.Length != 1 || IsHalf(op.Parameters[0].Type) || IsHalf(op.ReturnType)))
        {
            return false;
        }

        if (!BclRegistry.TryResolve(op, out var entry, out var handler) || entry.Model != BclModel.WideInteger)
        {
            throw new ContractLoweringException(
                $"'{operation.Syntax}' uses the {op.ContainingType.Name} operator '{op.Name}', which the prover does not model; only the operators the manual lists for Int128 and UInt128 are.");
        }

        // The checked operators (op_CheckedAddition, ...) are what a checked context binds; an unchecked one must still not
        // overflow where the scope's arithmetic rule says so, as for int and long.
        var isChecked = op.Name.StartsWith("op_Checked", StringComparison.Ordinal);
        var site = new BclSite
        {
            Entry = entry, IsOperator = true, Member = op, Arguments = args, Gamma = gamma, Location = operation.Syntax.GetLocation(),
            EmitObligations = emitObligations, Syntax = operation.Syntax.ToString(), ResultType = op.ReturnType,
            IsChecked = op.MethodKind == MethodKind.Conversion ? isChecked : MustNotOverflow(operation.Syntax, isChecked),
        };
        return RunBclHandler(handler, site, out result);
    }

    /// <summary><c>Half</c>: a numeric type modelled (or refused) on its own path.</summary>
    private static bool IsHalf(ITypeSymbol type) => string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(type), "System.Half", StringComparison.Ordinal);

    /// <summary>A call of an <c>Int128</c> or <c>UInt128</c> method the manifest does not list (as a wide-integer member, or as total and opaque, like <c>UInt128.ToString()</c>, #356): refused, never taken as an unknown value.</summary>
    private static void ThrowIfUnlistedWideIntegerMember(ISymbol member, SyntaxNode syntax)
    {
        if (WideIntegers.Is(member.ContainingType) && BclManifest.Find(member) is not { Model: BclModel.WideInteger or BclModel.Opaque })
        {
            throw new ContractLoweringException(
                $"'{syntax}' uses '{member.ContainingType.Name}.{member.Name}', which the prover does not model; only the members the manual lists for Int128 and UInt128 are.");
        }
    }

    /// <summary>The handler of <see cref="BclModel.WideInteger"/>: the constants, operators, conversions and <c>Equals</c> of <c>Int128</c> and <c>UInt128</c>.</summary>
    internal bool LowerWideIntegerMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.WideInteger);
        result = default!;
        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);

        // MaxValue, MinValue, Zero, One, NegativeOne
        if (site.Member is IPropertySymbol { IsStatic: true } constant && WideIntegers.Is(constant.Type, out var constSigned))
        {
            var (min, max) = WideIntegers.Bounds(constSigned);
            BigInteger? value = constant.Name switch
            {
                "MaxValue" => max,
                "MinValue" => min,
                "Zero" => BigInteger.Zero,
                "One" => BigInteger.One,
                "NegativeOne" when constSigned => BigInteger.MinusOne,
                _ => null,
            };
            if (value is null) return false;
            result = new SmtTypedTerm(CalendarArithmetic.FormatBigInt(value.Value), constant.Type);
            return true;
        }

        // x.Equals(y)
        if (site.Invocation is { } inv)
        {
            if (inv.TargetMethod.Name != "Equals" || site.Receiver is null || site.Arguments.Count != 1 ||
                !SymbolEqualityComparer.Default.Equals(site.Receiver.Type, site.Arguments[0].Type))
            {
                return false;
            }

            result = new SmtTypedTerm($"(= {site.Receiver.Term} {site.Arguments[0].Term})", boolType);
            return true;
        }

        if (site.Member is not IMethodSymbol op || !site.IsOperator)
        {
            return false;
        }

        if (op.MethodKind == MethodKind.Conversion)
        {
            return LowerWideIntegerConversion(op, site, out result);
        }

        var args = site.Arguments;
        if (args.Any(a => !SymbolEqualityComparer.Default.Equals(a.Type, op.ContainingType)))
        {
            return false;
        }

        var type = op.ContainingType;
        TryGetIntegralRange(type, out var range);
        var mustNotOverflow = site.IsChecked;
        switch (op.Name)
        {
            case "op_UnaryPlus" when args.Count == 1:
                result = args[0];
                return true;

            case "op_UnaryNegation" or "op_CheckedUnaryNegation" when args.Count == 1:
            {
                // -MinValue and (UInt128)-x for x != 0 do not fit: unchecked they wrap, checked they throw.
                var negated = $"(- {args[0].Term})";
                if (!mustNotOverflow)
                {
                    result = new SmtTypedTerm(WrapIntoRange(negated, range), type);
                    return true;
                }

                if (ChecksThrowingOperations(site.EmitObligations))
                {
                    EmitIntOverflowObligation("Negate", negated, range, site.Gamma, site.Location, args[0].Term);
                }

                // Under [CheckedArithmetic] the result wraps whether or not the overflow was refuted, as + - * do there.
                result = new SmtTypedTerm(_types.UseBitVec ? WrapIntoRange(negated, range) : negated, type);
                return true;
            }

            case "op_Increment" or "op_CheckedIncrement" or "op_Decrement" or "op_CheckedDecrement" when args.Count == 1:
            {
                var kind = op.Name.EndsWith("Increment", StringComparison.Ordinal) ? BinaryOperatorKind.Add : BinaryOperatorKind.Subtract;
                result = LowerBinaryOperator(kind, args[0], new SmtTypedTerm("1", type), type, site.Gamma, site.Location, site.EmitObligations, mustNotOverflow);
                return true;
            }
        }

        if (args.Count != 2)
        {
            return false;
        }

        var (l, r) = (args[0], args[1]);
        switch (op.Name)
        {
            case "op_Equality":
                result = new SmtTypedTerm($"(= {l.Term} {r.Term})", boolType);
                return true;
            case "op_Inequality":
                result = new SmtTypedTerm($"(not (= {l.Term} {r.Term}))", boolType);
                return true;
            case "op_LessThan":
                result = LowerOrdering(BinaryOperatorKind.LessThan, l.Term, r.Term, isBv: false);
                return true;
            case "op_LessThanOrEqual":
                result = LowerOrdering(BinaryOperatorKind.LessThanOrEqual, l.Term, r.Term, isBv: false);
                return true;
            case "op_GreaterThan":
                result = LowerOrdering(BinaryOperatorKind.GreaterThan, l.Term, r.Term, isBv: false);
                return true;
            case "op_GreaterThanOrEqual":
                result = LowerOrdering(BinaryOperatorKind.GreaterThanOrEqual, l.Term, r.Term, isBv: false);
                return true;
        }

        var binary = op.Name switch
        {
            "op_Addition" or "op_CheckedAddition" => BinaryOperatorKind.Add,
            "op_Subtraction" or "op_CheckedSubtraction" => BinaryOperatorKind.Subtract,
            "op_Multiply" or "op_CheckedMultiply" => BinaryOperatorKind.Multiply,
            "op_Division" or "op_CheckedDivision" => BinaryOperatorKind.Divide,
            "op_Modulus" => BinaryOperatorKind.Remainder,
            "op_BitwiseAnd" => BinaryOperatorKind.And,
            "op_BitwiseOr" => BinaryOperatorKind.Or,
            _ => BinaryOperatorKind.None,
        };
        if (binary == BinaryOperatorKind.None)
        {
            return false;
        }

        // The integer machinery of uint and ulong, at 128 bits: wrap-around or an Overflow obligation, C# division and its
        // throws (MinValue / -1 included, see LowerIntegerDivision), bit operations on 128-bit vectors.
        result = LowerBinaryOperator(binary, l, r, type, site.Gamma, site.Location, site.EmitObligations, mustNotOverflow);
        return true;
    }

    /// <summary>A conversion operator declared by <c>Int128</c> or <c>UInt128</c>, to or from an integer type, double, float or decimal.</summary>
    private bool LowerWideIntegerConversion(IMethodSymbol op, BclSite site, out SmtTypedTerm result)
    {
        result = default!;
        if (site.Arguments.Count != 1)
        {
            return false;
        }

        var inner = _translator.UnwrapRefinedIfApplicable(site.Arguments[0]);
        var source = op.Parameters[0].Type;
        var target = op.ReturnType;
        if (!SymbolEqualityComparer.Default.Equals(inner.Type, source))
        {
            return false;
        }

        var isChecked = op.Name == "op_CheckedExplicit";
        var gamma = site.Gamma;
        var loc = site.Location;
        var srcSort = _types.GetSort(source);
        var dstSort = _types.GetSort(target);
        if (InvolvesNativeInteger(source, target) || IsPlainIntegral(source, out _, out _, out _, out _) && IsPlainIntegral(target, out _, out _, out _, out _))
        {
            // Explicit: the low bits (wrap-around); checked: an Overflow obligation. A conversion that always fits keeps the value.
            // To and from nint and nuint this is done at each width of the process: the IL (the same on .NET 8 to 11) is conv.i,
            // conv.u, conv.ovf.i(.un) and conv.ovf.u.un of the low 64 bits after a check of the high ones, and conv.i8 or
            // conv.u8 the other way, which is truncation to the width (or its range, checked) and sign or zero extension.
            SmtTypedTerm Integral(string g) =>
                TryLowerIntegralOrEnumConversion(inner, target, isChecked, g, loc, out var converted) ? converted : ConvertIntegralOperand(inner, target);
            result = InvolvesNativeInteger(source, target) ? AtEachNativeWidth(gamma, Integral) : Integral(gamma);
            return true;
        }

        if (WideIntegers.Is(target, out var signed) && SmtFloat.IsFloatSort(srcSort))
        {
            result = LowerFloatToWideInteger(inner, target, signed, isChecked, gamma, loc, site.EmitObligations);
            return true;
        }

        if (WideIntegers.Is(target, out signed) && source.SpecialType == SpecialType.System_Decimal)
        {
            // Truncated toward zero. Every decimal fits Int128; (UInt128)m throws for m <= -1 (a value in (-1, 0) is 0).
            var truncated = ContractExpressionTranslator.TruncateToInt(inner.Term);
            if (!signed && ChecksThrowingOperations(site.EmitObligations))
            {
                EmitSafetyObligation("Overflow", $"Conversion of 'Decimal' to 'UInt128' must not be negative (OverflowException) in '{site.Syntax}'", loc, gamma,
                    $"(>= {truncated} 0)");
            }

            result = new SmtTypedTerm(truncated, target);
            return true;
        }

        if (WideIntegers.Is(source, out signed) && SmtFloat.IsFloatSort(dstSort))
        {
            result = LowerWideIntegerToFloat(inner, signed, target, dstSort, loc);
            return true;
        }

        if (WideIntegers.Is(source, out _) && target.SpecialType == SpecialType.System_Decimal)
        {
            // Exact, or OverflowException beyond decimal.MaxValue (2^96 - 1) in size.
            if (ChecksThrowingOperations(site.EmitObligations))
            {
                EmitSafetyObligation("Overflow", $"Conversion of '{source.Name}' to 'Decimal' must stay within decimal.MinValue..MaxValue (OverflowException) in '{site.Syntax}'",
                    loc, gamma, $"(and (<= {CalendarArithmetic.FormatBigInt(-DecimalMaxInteger)} {inner.Term}) (<= {inner.Term} {CalendarArithmetic.FormatBigInt(DecimalMaxInteger)}))");
            }

            var real = $"(to_real {inner.Term})";
            RecordDecimalShape(real, 0, DecimalMaxInteger);
            result = new SmtTypedTerm(real, target);
            return true;
        }

        return false;
    }

    /// <summary>
    /// <c>(Int128)d</c>, <c>(UInt128)d</c> of a double or float (a float widens to double exactly first). Truncated toward zero;
    /// unchecked, NaN is 0 and a value out of range saturates; checked, NaN and a value out of range throw OverflowException.
    /// </summary>
    private SmtTypedTerm LowerFloatToWideInteger(SmtTypedTerm inner, ITypeSymbol target, bool signed, bool isChecked, string gamma, Location loc, bool emitObligations)
    {
        var d = _types.GetSort(inner.Type) == SmtFloat.Double
            ? inner.Term
            : $"({SmtFloat.ToFp(SmtFloat.Double)} {SmtFloat.Rne} {inner.Term})";
        var (min, max) = WideIntegers.Bounds(signed);
        var lowLit = SmtFloat.ExactIntegerLiteral(signed ? min : BigInteger.Zero, SmtFloat.Double)!;
        var highLit = SmtFloat.ExactIntegerLiteral(max + 1, SmtFloat.Double)!;
        var truncated = FromBitVec($"((_ fp.to_{(signed ? "sbv" : "ubv")} 128) RTZ {d})", 128, signed);
        if (isChecked)
        {
            // false for NaN; fp.geq takes -0.0 as 0, which (UInt128)(-0.0) is.
            if (ChecksThrowingOperations(emitObligations))
            {
                EmitSafetyObligation("Overflow",
                    $"Conversion of '{inner.Type.Name}' to '{target.Name}' must stay within its range (OverflowException; NaN throws too)",
                    loc, gamma, $"(and (fp.geq {d} {lowLit}) (fp.lt {d} {highLit}))");
            }

            return new SmtTypedTerm(truncated, target);
        }

        var minStr = CalendarArithmetic.FormatBigInt(min);
        var maxStr = CalendarArithmetic.FormatBigInt(max);
        return new SmtTypedTerm(
            $"(ite (fp.isNaN {d}) 0 (ite (fp.leq {d} {lowLit}) {minStr} (ite (fp.geq {d} {highLit}) {maxStr} {truncated})))", target);
    }

    private const string TwoPow77 = "151115727451828646838272.0";

    /// <summary>
    /// <c>(double)x</c> and <c>(float)x</c> of an <c>Int128</c> or <c>UInt128</c>: rounded to nearest double, and for float that
    /// double rounded again. For a size in [2^88, 2^104) .NET 8 and 9 give another double, so there the value is only a finite
    /// non-zero double of the same sign as x, within 2^77 of it (a function of x: the same x gives the same double).
    /// </summary>
    private SmtTypedTerm LowerWideIntegerToFloat(SmtTypedTerm inner, bool signed, ITypeSymbol target, string dstSort, Location loc)
    {
        // A value that fits long (or ulong) is rounded from its 64-bit vector, as long's conversion is, which Z3 decides
        // quickly; a larger one from the exact real (a 128-bit vector tied to the Int is far slower).
        var x = inner.Term;
        var (smallMin, smallMax) = signed ? ((BigInteger)long.MinValue, (BigInteger)long.MaxValue) : (BigInteger.Zero, (BigInteger)ulong.MaxValue);
        var toDouble = SmtFloat.ToFp(SmtFloat.Double);
        var fromBits = $"({(signed ? toDouble : toDouble.Replace("to_fp", "to_fp_unsigned"))} {SmtFloat.Rne} {ToBitVec(x, 64, smallMin, smallMax)})";
        var fromReal = $"({toDouble} {SmtFloat.Rne} (to_real {x}))";
        var isKnown = TryParseNumeral(x, out var known);
        if (isKnown && known >= smallMin && known <= smallMax)
        {
            return Finish(fromBits);
        }

        var low = CalendarArithmetic.FormatBigInt(BigInteger.One << 88);
        var high = CalendarArithmetic.FormatBigInt(BigInteger.One << 104);
        var size = signed ? $"(ite (< {x} 0) (- {x}) {x})" : x;
        var unsure = $"(and (<= {low} {size}) (< {size} {high}))";
        DeclareOnce($"(declare-fun ver-wide-int-to-f64 (Int) {SmtFloat.Double})");
        var other = $"(ver-wide-int-to-f64 {x})";
        if (_inQuantifierDepth == 0 && _statedFacts.Add(other))
        {
            // .NET 8 and 9 add two exact parts and round once, losing at most the low 24 bits of a 76-bit part: the error is
            // far below 2^77 (2^50 at most in a run over 3.2 million values), and the sum is never zero there.
            var error = $"(- {SmtFloat.ToReal(other)} (to_real {x}))";
            AssumeModelled(
                $"(=> {unsure} (and (not (fp.isNaN {other})) (not (fp.isInfinite {other})) (not (fp.isZero {other})) " +
                $"(=> (> {x} 0) (fp.isPositive {other})) (=> (< {x} 0) (fp.isNegative {other})) " +
                $"(<= (- {TwoPow77}) {error}) (<= {error} {TwoPow77})))",
                PremiseKind.IntegerRounding, $"(double) of {target.Name} source {x}", loc);
        }

        // Only a value past long (or ulong) can be in [2^88, 2^104), so the common case stays on the 64-bit vector alone.
        var large = $"(ite {unsure} {other} {fromReal})";
        return Finish(isKnown
            ? large
            : $"(ite (and (<= {CalendarArithmetic.FormatBigInt(smallMin)} {x}) (<= {x} {CalendarArithmetic.FormatBigInt(smallMax)})) {fromBits} {large})");

        SmtTypedTerm Finish(string asDouble) =>
            new(dstSort == SmtFloat.Double ? asDouble : $"({SmtFloat.ToFp(SmtFloat.Single)} {SmtFloat.Rne} {asDouble})", target);
    }
}
