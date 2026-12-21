using System;
using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Bcl;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// <c>System.Half</c> (#194): IEEE 754 binary16, Z3's <c>Float16</c>. Its operators and conversions are methods of a
/// library struct, so each is a manifest member (Bcl/BclManifest.Data.cs) lowered here.
/// </summary>
/// <remarks>
/// <para>
/// .NET computes <c>+ - * /</c> on Half by converting both operands to float, operating, and rounding the float result to
/// binary16. float has 24 significand bits, at least 2 * 11 + 2, so that second rounding gives the binary16 result rounded
/// once (Figueroa), which is what Z3's <c>fp.add</c> and the others on <c>Float16</c> compute. <c>%</c> is fmod, which is
/// exact; <c>++</c> and <c>--</c> add and subtract 1 the same way. The comparisons are IEEE comparisons, and
/// <c>Equals</c> says NaN equals NaN, as <c>double.Equals</c> does.
/// </para>
/// <para>
/// Conversions: from double, float and the integers, rounded to nearest (ties to even) once, overflowing to infinity at
/// 65520; to double and float, exact; to an integer, truncated, throwing <c>OverflowException</c> in the checked form
/// (<c>op_CheckedExplicit</c>) for NaN, the infinities and values out of range, and unspecified out of range in the
/// unchecked form (the runtimes give different answers). To decimal is <c>(decimal)(float)h</c> on every runtime, with
/// the model of float to decimal. From decimal the runtimes differ (.NET 8 to 10 go through float, .NET 11 rounds the
/// decimal itself), so only what holds for both is stated. scripts/probes/HalfModel checks every one of these facts
/// against the runtime, on all operand pairs.
/// </para>
/// </remarks>
internal sealed partial class CfgSsaLowerer
{
    /// <summary>
    /// An operator of <c>System.Half</c> (<c>+ - * / %</c>, the comparisons, unary <c>-</c> and <c>+</c>, <c>++</c> and
    /// <c>--</c>), through its manifest entry. False when <paramref name="op"/> is not a Half operator; refused (VER101)
    /// when it is one the manifest does not list.
    /// </summary>
    private bool TryLowerHalfOperator(IMethodSymbol? op, IReadOnlyList<SmtTypedTerm> args, ITypeSymbol resultType, string gamma, Location loc,
        bool emitObligations, string syntax, out SmtTypedTerm result)
    {
        result = default!;
        if (op is not { MethodKind: MethodKind.UserDefinedOperator } || !SmtFloat.IsHalfType(op.ContainingType))
        {
            return false;
        }

        if (!BclRegistry.TryResolve(op, out var entry, out var handler) || args.Count is not (1 or 2))
        {
            throw new ContractLoweringException($"'{syntax}': the System.Half operator '{op.Name}' is not modelled.");
        }

        var site = new BclSite
        {
            Entry = entry, IsOperator = true, OperatorKind = HalfBinaryKind(op.Name), Left = args.Count == 2 ? args[0] : null,
            Right = args.Count == 2 ? args[1] : null, Operand = args.Count == 1 ? args[0] : null, ResultType = resultType,
            Gamma = gamma, Location = loc, EmitObligations = emitObligations, Syntax = syntax,
        };
        return RunBclHandler(handler, site, out result);
    }

    private static BinaryOperatorKind HalfBinaryKind(string name) => name switch
    {
        "op_Addition" => BinaryOperatorKind.Add,
        "op_Subtraction" => BinaryOperatorKind.Subtract,
        "op_Multiply" => BinaryOperatorKind.Multiply,
        "op_Division" => BinaryOperatorKind.Divide,
        "op_Modulus" => BinaryOperatorKind.Remainder,
        "op_Equality" => BinaryOperatorKind.Equals,
        "op_Inequality" => BinaryOperatorKind.NotEquals,
        "op_LessThan" => BinaryOperatorKind.LessThan,
        "op_LessThanOrEqual" => BinaryOperatorKind.LessThanOrEqual,
        "op_GreaterThan" => BinaryOperatorKind.GreaterThan,
        "op_GreaterThanOrEqual" => BinaryOperatorKind.GreaterThanOrEqual,
        _ => BinaryOperatorKind.None,
    };

    /// <summary>The operator method name of a manifest entry (<c>op_Addition</c> of <c>M:System.Half.op_Addition(...)</c>).</summary>
    private static string MemberName(BclEntry entry)
    {
        var id = entry.DocId;
        var open = id.IndexOf('(');
        var end = open < 0 ? id.Length : open;
        var dot = id.LastIndexOf('.', end - 1);
        return id.Substring(dot + 1, end - dot - 1);
    }

    /// <summary>Half <c>+ - * / %</c>, unary <c>-</c> and <c>+</c>, <c>++</c> and <c>--</c>: binary16 operations, rounded to nearest, ties to even.</summary>
    internal bool LowerHalfArithmetic(BclSite site, out SmtTypedTerm result)
    {
        var entry = BclRegistry.Require(site, BclModel.HalfArithmetic);
        result = default!;
        var name = MemberName(entry);
        if (site.Left is { } left && site.Right is { } right)
        {
            if (site.OperatorKind is not (BinaryOperatorKind.Add or BinaryOperatorKind.Subtract or BinaryOperatorKind.Multiply or
                BinaryOperatorKind.Divide or BinaryOperatorKind.Remainder))
            {
                return false;
            }

            var (l, r, u) = _translator.UnifyNumericPair(left, right);
            if (_types.GetSort(u) != SmtFloat.Half)
            {
                return false;
            }

            result = LowerFloatOperator(site.OperatorKind, l, r, SmtFloat.Half, site.ResultType!, site.EmitObligations);
            return true;
        }

        if (site.Operand is not { } operand)
        {
            return false;
        }

        var x = _translator.UnwrapRefinedIfApplicable(operand);
        if (_types.GetSort(x.Type) != SmtFloat.Half)
        {
            return false;
        }

        var one = SmtFloat.Literal(1.0, SmtFloat.Half);
        result = name switch
        {
            "op_UnaryNegation" => new SmtTypedTerm($"(fp.neg {x.Term})", x.Type),
            "op_UnaryPlus" => x,
            "op_Increment" => new SmtTypedTerm($"(fp.add {SmtFloat.Rne} {x.Term} {one})", x.Type),
            "op_Decrement" => new SmtTypedTerm($"(fp.sub {SmtFloat.Rne} {x.Term} {one})", x.Type),
            _ => null!,
        };
        return result is not null;
    }

    /// <summary>
    /// A conversion to or from Half (see the remarks). The checked form is the <c>op_CheckedExplicit</c> member, whatever
    /// the context: that is the method the compiler called.
    /// </summary>
    internal bool LowerHalfConversion(BclSite site, out SmtTypedTerm result)
    {
        var entry = BclRegistry.Require(site, BclModel.HalfConversion);
        result = default!;
        var inner = _translator.UnwrapRefinedIfApplicable(site.Operand!);
        var target = site.Target!;
        var srcSort = _types.GetSort(inner.Type);
        var dstSort = _types.GetSort(target);
        var isChecked = MemberName(entry) == "op_CheckedExplicit";
        if (srcSort == SmtFloat.Half && WideIntegers.Is(target, out var wideSigned))
        {
            // (Int128)h is (Int128)(double)h on .NET 8 to 11, checked and unchecked (Half to double is exact): truncated,
            // NaN 0 and the infinities saturated unchecked; checked, NaN, the infinities and (for UInt128) any negative
            // value but -0 throw.
            result = LowerFloatToWideInteger(inner, target, wideSigned, isChecked, site.Gamma, site.Location, site.EmitObligations);
            return true;
        }

        if (dstSort == SmtFloat.Half && WideIntegers.Is(inner.Type, out _))
        {
            result = WideIntegerToHalf(inner.Term, target);
            return true;
        }

        if (srcSort == SmtFloat.Half && IsNativeInteger(target))
        {
            // Every finite Half fits nint at both widths, so the width only matters for the range checks: truncated, and the
            // checked form throws for NaN, the infinities and (to nuint) a value at or below -1.
            result = AtEachNativeWidth(site.Gamma, g =>
                TryLowerRealToIntegral(inner, target, isChecked, g, site.Location, out var r) ? r : throw new ContractLoweringException($"'{site.Syntax}' is not modelled."));
            return true;
        }

        if (dstSort == SmtFloat.Half && IsNativeInteger(inner.Type))
        {
            // Rounded once to nearest, the value being in the range of the width (the same at both).
            result = AtEachNativeWidth(site.Gamma, _ => IntegerToHalf(inner, target));
            return true;
        }

        if (srcSort == SmtFloat.Half && target.TypeKind != TypeKind.Enum && TryGetIntegralBounds(target, out _, out _, out _, out _))
        {
            return TryLowerRealToIntegral(inner, target, isChecked, site.Gamma, site.Location, out result);
        }

        if (dstSort == SmtFloat.Half && inner.Type.TypeKind != TypeKind.Enum && TryGetIntegralBounds(inner.Type, out _, out _, out _, out _))
        {
            // Rounded to nearest once; at or beyond 65520 in size, infinity.
            result = IntegerToHalf(inner, target);
            return true;
        }

        if ((srcSort == SmtFloat.Half && target.SpecialType == SpecialType.System_Decimal) ||
            (dstSort == SmtFloat.Half && inner.Type.SpecialType == SpecialType.System_Decimal))
        {
            return TryLowerFloatDecimalConversion(inner, target, site.Syntax, site.Gamma, site.Location, site.EmitObligations, out result);
        }

        if ((srcSort == SmtFloat.Half && dstSort is SmtFloat.Single or SmtFloat.Double) ||
            (dstSort == SmtFloat.Half && srcSort is SmtFloat.Single or SmtFloat.Double))
        {
            // To float and double: exact. From them: rounded to nearest once (not through float for a double).
            result = new SmtTypedTerm($"({SmtFloat.ToFp(dstSort)} {SmtFloat.Rne} {inner.Term})", target);
            return true;
        }

        throw new ContractLoweringException($"'{site.Syntax}': this conversion of System.Half ('{inner.Type}' to '{target}') is not modelled.");
    }

    /// <summary>
    /// An integer of a C# integer type (or <c>char</c>, <c>nint</c>, <c>nuint</c>) to Half. A type of at most 8 bits converts
    /// exactly (and is remembered as that integer); a wider one in the Int sort is clamped to 2^16 as
    /// <see cref="WideIntegerToHalf"/> does, which Z3 decides far faster than a conversion of the whole width.
    /// </summary>
    private SmtTypedTerm IntegerToHalf(SmtTypedTerm inner, ITypeSymbol target)
    {
        if (TryGetIntegralBounds(inner.Type, out _, out _, out var bits, out _) && bits <= 8 && TryLowerIntegralToFloat(inner, target, out var exact))
        {
            return exact;
        }

        return _types.GetSort(inner.Type) == "Int" ? WideIntegerToHalf(inner.Term, target) : _translator.ConvertTo(inner, target);
    }

    /// <summary>
    /// <c>(Half)x</c> of an <c>Int128</c> or <c>UInt128</c>: rounded once to nearest (.NET goes through double, and every value
    /// whose double is not exact is far beyond 65520, where both give infinity). Clamped to 2^16 first, which rounds to
    /// infinity as well, so the conversion is from a 32-bit vector.
    /// </summary>
    private SmtTypedTerm WideIntegerToHalf(string x, ITypeSymbol target)
    {
        var limit = new System.Numerics.BigInteger(65536);
        string clamped;
        if (TryParseNumeral(x, out var known))
        {
            clamped = CalendarArithmetic.FormatBigInt(System.Numerics.BigInteger.Max(-limit, System.Numerics.BigInteger.Min(limit, known)));
        }
        else
        {
            clamped = $"(ite (< {x} (- 65536)) (- 65536) (ite (> {x} 65536) 65536 {x}))";
        }

        return new SmtTypedTerm($"({SmtFloat.ToFp(SmtFloat.Half)} {SmtFloat.Rne} {ToBitVec(clamped, 32, -limit, limit)})", target);
    }

    /// <summary>
    /// <c>(Half)m</c> for a decimal <c>m</c>. .NET 8 to 10 compute <c>(Half)(float)m</c>, .NET 11 rounds <c>m</c> itself.
    /// Both lie between the roundings of <c>m - e</c> and <c>m + e</c>, <c>e = |m| / 2^22</c> (the bound of decimal to
    /// float, see <see cref="TryLowerFloatDecimalConversion"/>): rounding is monotone. Never NaN, with the sign of
    /// <c>m</c>, a zero for zero. A constant with few digits (<c>1.5m</c>) is exact this way.
    /// </summary>
    private SmtTypedTerm DecimalToHalf(string m, ITypeSymbol target, Location loc)
    {
        const string function = "ver-dec-to-f16";
        DeclareOnce($"(declare-fun {function} (Real) {SmtFloat.Half})");
        var result = $"({function} {m})";
        if (_inQuantifierDepth == 0 && _statedFacts.Add(result))
        {
            var size = $"(ite (>= {m} 0.0) {m} (- {m}))";
            var error = $"(* (/ 1.0 4194304.0) {size})";
            var toHalf = SmtFloat.ToFp(SmtFloat.Half);
            AssumeModelled(
                $"(and (not (fp.isNaN {result})) (fp.leq ({toHalf} {SmtFloat.Rne} (- {m} {error})) {result}) (fp.leq {result} ({toHalf} {SmtFloat.Rne} (+ {m} {error}))) " +
                $"(=> (> {m} 0.0) (fp.isPositive {result})) (=> (< {m} 0.0) (fp.isNegative {result})) (=> (= {m} 0.0) (fp.isZero {result})))",
                PremiseKind.DecimalRounding, "how .NET converts a decimal to Half", loc);
        }

        return new SmtTypedTerm(result, target);
    }
}
