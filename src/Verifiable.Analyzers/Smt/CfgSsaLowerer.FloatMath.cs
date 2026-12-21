using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// The transcendental and algebraic members of <c>Math</c>, <c>MathF</c>, <c>double</c> and <c>float</c>, and the ones
/// IEEE 754 specifies exactly (#199).
/// </summary>
/// <remarks>
/// <para>
/// <c>Exp</c>, <c>Log</c>, <c>Sin</c>, <c>Pow</c> and the like call the platform's C library (glibc, the Windows CRT,
/// Apple's libm), whose results differ by a unit in the last place or more between platforms and versions, and are not
/// always the correctly rounded result (glibc's <c>Tanh</c> of a tiny <c>x</c> is the next double above <c>x</c>, and its
/// <c>Cbrt</c> of the double below 1 is above 1). So no call is computed, not even with constant arguments: each call is a
/// fresh value (as <c>Math.Sqrt</c> of a variable is), with only facts that hold whatever the platform: the results IEEE 754
/// and C Annex F fix exactly (NaN, the infinities, signed zeros, <c>Exp(0) == 1</c>, <c>Pow(x, 0) == 1</c>, ...), where the
/// result is NaN, its sign, ranges such as <c>[-1, 1]</c> for <c>Sin</c>, <c>Cos</c> and <c>Tanh</c>, and bounds
/// (<c>|Atan2(y, x)| &lt;= 3.1416</c>, <c>Exp(x) &gt;= 1</c> for <c>x &gt;= 1e-6</c>) kept far enough from the exact bound
/// that an error of many units in the last place cannot cross it. Two calls with the same argument are not known to be
/// equal (the JIT may fold one at compile time with another C library). Inside a quantifier no fresh value can be made,
/// so these calls are refused there.
/// </para>
/// <para>
/// <c>CopySign</c>, <c>ScaleB</c>, <c>ILogB</c>, <c>MaxNumber</c>, <c>MinNumber</c>, <c>BitIncrement</c> and
/// <c>BitDecrement</c> are managed code with one exact result on every platform: they are modelled exactly, with
/// <c>fp.to_ieee_bv</c> for the bit-level ones. <c>Round(x, digits)</c> changed in .NET 11 (it rounds the exact binary
/// value; .NET 8 to 10 multiply by <c>10^digits</c>, round and divide), so with digits above 0 only what both satisfy is
/// stated; with 0 digits it is <c>Round(x, mode)</c> on every runtime. scripts/probes/FloatMath checks all of this against
/// the runtime it runs on.
/// </para>
/// </remarks>
internal sealed partial class CfgSsaLowerer
{
    /// <summary>The largest digits argument of <c>Math.Round(double, int)</c> (and <c>MathF.Round(float, int)</c>) that no runtime rejects.</summary>
    internal const int MaxDoubleRoundDigits = 15;

    internal const int MaxSingleRoundDigits = 6;

    /// <summary>
    /// A member of <paramref name="name"/> on Math, MathF, double or float that this file models, or null. The parameters
    /// are those of the member (the first is double or float); <paramref name="x"/> is the first argument converted to it.
    /// </summary>
    private string? TryLowerFloatMathMember(
        IInvocationOperation inv, string name, IReadOnlyList<SmtTypedTerm> args, string x, string sort, ITypeSymbol returnType)
    {
        var method = inv.TargetMethod;
        var p = method.Parameters;
        var floatType = p[0].Type;
        bool IsFloat(int i) => i < p.Length && SymbolEqualityComparer.Default.Equals(p[i].Type, floatType);
        bool IsInt(int i) => i < p.Length && p[i].Type.SpecialType == SpecialType.System_Int32;
        string Arg(int i) => _translator.ConvertTo(args[i], p[i].Type).Term;
        if (!SymbolEqualityComparer.Default.Equals(returnType, floatType) && name != "ILogB")
            return null;

        switch (name)
        {
            case "Exp" or "Log" or "Log2" or "Log10" or "Cbrt" or "Sin" or "Cos" or "Tan" or "Asin" or "Acos" or "Atan" or "Sinh" or "Cosh" or "Tanh"
                when p.Length == 1:
                return LowerTranscendental(name, new[] { x }, sort, returnType);
            case "Pow" or "Atan2" or "Hypot" when p.Length == 2 && IsFloat(1):
                return LowerTranscendental(name, new[] { x, Arg(1) }, sort, returnType);
            case "CopySign" when p.Length == 2 && IsFloat(1):
                return LowerCopySign(x, Arg(1), inv.Arguments.First(a => SymbolEqualityComparer.Default.Equals(a.Parameter, p[1])).Value, sort);
            case "MaxNumber" when p.Length == 2 && IsFloat(1):
            {
                // IEEE 754:2019 maximumNumber: a NaN operand loses to a number, and +0 is above -0.
                var y = Arg(1);
                return $"(ite (fp.isNaN {x}) {y} (ite (fp.isNaN {y}) {x} (ite (fp.gt {x} {y}) {x} (ite (fp.gt {y} {x}) {y} (ite (fp.isNegative {y}) {x} {y})))))";
            }
            case "MinNumber" when p.Length == 2 && IsFloat(1):
            {
                var y = Arg(1);
                return $"(ite (fp.isNaN {x}) {y} (ite (fp.isNaN {y}) {x} (ite (fp.lt {x} {y}) {x} (ite (fp.lt {y} {x}) {y} (ite (fp.isNegative {x}) {x} {y})))))";
            }
            case "BitIncrement" or "BitDecrement" when p.Length == 1:
                return LowerBitStep(x, sort, up: name == "BitIncrement");
            case "ScaleB" when p.Length == 2 && IsInt(1):
                return LowerScaleB(x, IntArgumentAsBitVec(args[1], p[1].Type), sort);
            case "ILogB" when p.Length == 1 && returnType.SpecialType == SpecialType.System_Int32:
                return LowerILogB(x, sort, returnType);
            case "Round" when p.Length is 2 or 3 && IsInt(1) && (p.Length == 2 || p[2].Type.Name == "MidpointRounding"):
                return LowerRoundDigits(inv, x, sort, returnType);
        }

        return null;
    }

    private string IntArgumentAsBitVec(SmtTypedTerm arg, ITypeSymbol intType)
    {
        var term = _translator.ConvertTo(arg, intType).Term;
        return ContractExpressionTranslator.IsBitVecSort(_types.GetSort(intType)) ? term : ToBitVec(term, 32, int.MinValue, int.MaxValue);
    }

    // ---- the platform's C library: a fresh value with the facts every platform agrees on ----------------------------

    /// <summary>A literal of <paramref name="sort"/> (float rounds the double, as a C# float literal does).</summary>
    private static string FLit(double v, string sort) => SmtFloat.Literal(v, sort);

    private static string FInf(string sort, bool negative = false)
    {
        var (e, s) = SmtFloat.Widths(sort);
        return $"(_ {(negative ? "-oo" : "+oo")} {e} {s})";
    }

    private string LowerTranscendental(string name, string[] operands, string sort, ITypeSymbol returnType)
    {
        if (_inQuantifierDepth > 0 || _specSumDepth > 0 || _inSpecQuantifierDepth > 0 || _assertionBinders.Count > 0 || operands.Any(o => BoundNameToken.IsMatch(o)))
        {
            throw new ContractLoweringException(
                $"'{name}' calls the platform's math library, whose result is not fixed, so it is not modelled inside Spec.ForAll, Spec.Exists, Spec.Sum or a LINQ lambda; compute it in a local first.");
        }

        var r = BindSsaValue(name.ToLowerInvariant(), new SmtTypedTerm(SmtFloat.PositiveZero(sort), returnType), isFreshFreeSymbol: true).Term;
        var facts = TranscendentalFacts(name, operands, r, sort);
        AssumeModelled($"(and {string.Join(" ", facts)})", PremiseKind.FloatMathFact, $"{name} of {string.Join(", ", operands)}", Location.None);
        return r;
    }

    /// <summary>
    /// What every platform's result <paramref name="r"/> satisfies (see the remarks). Each fact is checked against the
    /// runtime by scripts/probes/FloatMath; keep the two in step.
    /// </summary>
    internal static List<string> TranscendentalFacts(string name, string[] operands, string r, string sort)
    {
        var single = sort == SmtFloat.Single;
        string L(double v) => FLit(v, sort);
        var zero = SmtFloat.PositiveZero(sort);
        var one = L(1);
        var posInf = FInf(sort);
        var negInf = FInf(sort, negative: true);
        string Nan(string t) => $"(fp.isNaN {t})";
        string Inf(string t) => $"(fp.isInfinite {t})";
        string Zero(string t) => $"(fp.isZero {t})";
        string Finite(string t) => $"(not (or (fp.isNaN {t}) (fp.isInfinite {t})))";
        string In(string t, double lo, double hi) => $"(and (fp.geq {t} {L(lo)}) (fp.leq {t} {L(hi)}))";
        string Pos(string t) => $"(fp.gt {t} {zero})";
        string Neg(string t) => $"(fp.lt {t} {zero})";
        string Imp(string a, string b) => $"(=> {a} {b})";

        // Thresholds kept away from the point where the exact result crosses 0 or 1, and bounds above pi and pi/2 by
        // about 2e-6 relative (some 30 units in the last place of float): an error of a few units cannot cross them.
        var margin = single ? 1e-3 : 1e-6;
        var coshMargin = single ? 0.1 : 1e-3;
        var overflowFree = single ? 88.0 : 709.0; // Exp, Sinh and Cosh are finite up to here
        var underflowFree = single ? -87.0 : -708.0; // Exp is not 0 from here
        var hypotFinite = single ? 1e37 : 1e307;
        const double piBound = 3.1416, halfPiBound = 1.5708;

        var x = operands[0];
        var facts = new List<string>();
        switch (name)
        {
            case "Exp":
                facts.Add(Imp(Nan(x), Nan(r)));
                facts.Add(Imp($"(= {x} {posInf})", $"(= {r} {posInf})"));
                facts.Add(Imp($"(= {x} {negInf})", $"(= {r} {zero})"));
                facts.Add(Imp(Zero(x), $"(= {r} {one})"));
                facts.Add(Imp($"(not {Nan(x)})", $"(fp.isPositive {r})"));
                facts.Add(Imp($"(fp.leq {x} {L(overflowFree)})", $"(not {Inf(r)})"));
                facts.Add(Imp($"(fp.geq {x} {L(underflowFree)})", Pos(r)));
                facts.Add(Imp($"(fp.geq {x} {L(margin)})", $"(fp.geq {r} {one})"));
                facts.Add(Imp($"(fp.leq {x} {L(-margin)})", $"(fp.leq {r} {one})"));
                break;
            case "Log" or "Log2" or "Log10":
                facts.Add(Imp($"(or {Nan(x)} {Neg(x)})", Nan(r)));
                facts.Add(Imp(Zero(x), $"(= {r} {negInf})"));
                facts.Add(Imp($"(= {x} {posInf})", $"(= {r} {posInf})"));
                facts.Add(Imp($"(fp.eq {x} {one})", Zero(r)));
                facts.Add(Imp($"(and {Pos(x)} (not {Inf(x)}))", Finite(r)));
                facts.Add(Imp($"(fp.geq {x} {L(1 + margin)})", Pos(r)));
                facts.Add(Imp($"(and {Pos(x)} (fp.leq {x} {L(1 - margin)}))", Neg(r)));
                break;
            case "Sin":
                facts.Add(Imp($"(not {Finite(x)})", Nan(r)));
                facts.Add(Imp(Finite(x), In(r, -1, 1)));
                facts.Add(Imp(Zero(x), $"(= {r} {x})"));
                facts.Add(Imp($"(and {Pos(x)} (fp.leq {x} {L(3)}))", $"(fp.geq {r} {zero})"));
                facts.Add(Imp($"(and {Neg(x)} (fp.geq {x} {L(-3)}))", $"(fp.leq {r} {zero})"));
                break;
            case "Cos":
                facts.Add(Imp($"(not {Finite(x)})", Nan(r)));
                facts.Add(Imp(Finite(x), In(r, -1, 1)));
                facts.Add(Imp(Zero(x), $"(= {r} {one})"));
                facts.Add(Imp(In(x, -1.5, 1.5), Pos(r)));
                break;
            case "Tan":
                facts.Add(Imp($"(not {Finite(x)})", Nan(r)));
                facts.Add(Imp(Finite(x), Finite(r)));
                facts.Add(Imp(Zero(x), $"(= {r} {x})"));
                facts.Add(Imp($"(and {Pos(x)} (fp.leq {x} {L(1.5)}))", $"(fp.geq {r} {zero})"));
                facts.Add(Imp($"(and {Neg(x)} (fp.geq {x} {L(-1.5)}))", $"(fp.leq {r} {zero})"));
                break;
            case "Asin":
                facts.Add(Imp($"(not {In(x, -1, 1)})", Nan(r)));
                facts.Add(Imp(In(x, -1, 1), In(r, -halfPiBound, halfPiBound)));
                facts.Add(Imp(Zero(x), $"(= {r} {x})"));
                facts.Add(Imp($"(and {Pos(x)} {In(x, -1, 1)})", $"(fp.geq {r} {zero})"));
                facts.Add(Imp($"(and {Neg(x)} {In(x, -1, 1)})", $"(fp.leq {r} {zero})"));
                break;
            case "Acos":
                facts.Add(Imp($"(not {In(x, -1, 1)})", Nan(r)));
                facts.Add(Imp(In(x, -1, 1), $"(and (fp.isPositive {r}) (fp.leq {r} {L(piBound)}))"));
                facts.Add(Imp($"(fp.eq {x} {one})", $"(= {r} {zero})"));
                break;
            case "Atan":
                facts.Add(Imp(Nan(x), Nan(r)));
                facts.Add(Imp($"(not {Nan(x)})", In(r, -halfPiBound, halfPiBound)));
                facts.Add(Imp(Zero(x), $"(= {r} {x})"));
                facts.Add(Imp(Pos(x), $"(fp.geq {r} {zero})"));
                facts.Add(Imp(Neg(x), $"(fp.leq {r} {zero})"));
                break;
            case "Sinh":
                facts.Add(Imp(Nan(x), Nan(r)));
                facts.Add(Imp($"(or {Zero(x)} {Inf(x)})", $"(= {r} {x})"));
                facts.Add(Imp(Pos(x), $"(fp.geq {r} {zero})"));
                facts.Add(Imp(Neg(x), $"(fp.leq {r} {zero})"));
                facts.Add(Imp(In(x, -overflowFree, overflowFree), $"(not {Inf(r)})"));
                break;
            case "Cosh":
                facts.Add(Imp(Nan(x), Nan(r)));
                facts.Add(Imp(Inf(x), $"(= {r} {posInf})"));
                facts.Add(Imp(Zero(x), $"(= {r} {one})"));
                facts.Add(Imp($"(not {Nan(x)})", Pos(r)));
                facts.Add(Imp($"(or (fp.geq {x} {L(coshMargin)}) (fp.leq {x} {L(-coshMargin)}))", $"(fp.geq {r} {one})"));
                facts.Add(Imp(In(x, -overflowFree, overflowFree), $"(not {Inf(r)})"));
                break;
            case "Tanh":
                facts.Add(Imp(Nan(x), Nan(r)));
                facts.Add(Imp(Zero(x), $"(= {r} {x})"));
                facts.Add(Imp($"(= {x} {posInf})", $"(= {r} {one})"));
                facts.Add(Imp($"(= {x} {negInf})", $"(= {r} {L(-1)})"));
                facts.Add(Imp($"(not {Nan(x)})", In(r, -1, 1)));
                facts.Add(Imp(Pos(x), $"(fp.geq {r} {zero})"));
                facts.Add(Imp(Neg(x), $"(fp.leq {r} {zero})"));
                break;
            case "Cbrt":
                facts.Add(Imp(Nan(x), Nan(r)));
                facts.Add(Imp($"(or {Zero(x)} {Inf(x)})", $"(= {r} {x})"));
                facts.Add(Imp(Pos(x), Pos(r)));
                facts.Add(Imp(Neg(x), Neg(r)));
                facts.Add(Imp(Finite(x), $"(not {Inf(r)})"));
                break;
            case "Pow":
            {
                var y = operands[1];
                facts.Add(Imp(Zero(y), $"(= {r} {one})"));
                facts.Add(Imp($"(fp.eq {x} {one})", $"(= {r} {one})"));
                facts.Add(Imp($"(and (not {Zero(y)}) (not (fp.eq {x} {one})) (or {Nan(x)} {Nan(y)}))", Nan(r)));
                facts.Add(Imp($"(and {Pos(x)} (not {Nan(y)}))", $"(fp.isPositive {r})"));
                facts.Add(Imp($"(and {Neg(x)} (not {Inf(x)}) {Finite(y)} (not (fp.eq {y} (fp.roundToIntegral RTZ {y}))))", Nan(r)));
                facts.Add(Imp($"(and (fp.eq {x} {L(-1)}) {Inf(y)})", $"(= {r} {one})"));
                facts.Add(Imp($"(and {Zero(x)} {Pos(y)})", Zero(r)));
                facts.Add(Imp($"(and {Zero(x)} {Neg(y)})", Inf(r)));
                facts.Add(Imp($"(and (= {x} {posInf}) {Pos(y)})", $"(= {r} {posInf})"));
                facts.Add(Imp($"(and (= {x} {posInf}) {Neg(y)})", $"(= {r} {zero})"));
                break;
            }
            case "Atan2":
            {
                // Atan2(y, x): the first operand is y.
                var y = x;
                var xx = operands[1];
                var nan = $"(or {Nan(y)} {Nan(xx)})";
                facts.Add(Imp(nan, Nan(r)));
                facts.Add(Imp($"(not {nan})", $"(and {In(r, -piBound, piBound)} (= (fp.isNegative {r}) (fp.isNegative {y})))"));
                facts.Add(Imp($"(and {Zero(y)} (fp.isPositive {xx}))", $"(= {r} {y})"));
                break;
            }
            case "Hypot":
            {
                var y = operands[1];
                var inf = $"(or {Inf(x)} {Inf(y)})";
                var nan = $"(or {Nan(x)} {Nan(y)})";
                facts.Add(Imp(inf, $"(= {r} {posInf})"));
                facts.Add(Imp($"(and (not {inf}) {nan})", Nan(r)));
                facts.Add(Imp($"(not {nan})", $"(fp.isPositive {r})"));
                facts.Add(Imp($"(and {Zero(y)} (not {Nan(x)}))", $"(= {r} (fp.abs {x}))"));
                facts.Add(Imp($"(and {Zero(x)} (not {Nan(y)}))", $"(= {r} (fp.abs {y}))"));
                facts.Add(Imp($"(and (fp.leq (fp.abs {x}) {L(hypotFinite)}) (fp.leq (fp.abs {y}) {L(hypotFinite)}))", $"(not {Inf(r)})"));
                break;
            }
            default:
                throw new InvalidOperationException(name);
        }

        return facts;
    }

    // ---- exact members -----------------------------------------------------------------------------------------------

    /// <summary>
    /// <c>CopySign(x, y)</c>: the size of <c>x</c> with the sign of <c>y</c>; NaN when <c>x</c> is NaN. A NaN <c>y</c> has a
    /// sign bit too (<c>double.NaN</c>'s is set), which the model does not hold: either sign, chosen afresh at each call.
    /// </summary>
    private string LowerCopySign(string x, string y, IOperation yOperation, string sort)
    {
        var size = $"(fp.abs {x})";
        var bySign = $"(ite (fp.isNegative {y}) (fp.neg {size}) {size})";
        string withNan;
        if (IsNeverNaN(yOperation))
        {
            withNan = bySign;
        }
        else
        {
            if (_specSumDepth > 0 || _inSpecQuantifierDepth > 0 || _assertionBinders.Count > 0 || BoundNameToken.IsMatch(y))
                throw new ContractLoweringException("CopySign with a sign that may be NaN is not modelled inside Spec.ForAll, Spec.Exists, Spec.Sum or a LINQ lambda.");
            var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);
            var nanSign = BindSsaValue("copySignNan", new SmtTypedTerm("false", boolType), isFreshFreeSymbol: true).Term;
            withNan = $"(ite (fp.isNaN {y}) (ite {nanSign} (fp.neg {size}) {size}) {bySign})";
        }

        return $"(ite (fp.isNaN {x}) {x} {withNan})";
    }

    /// <summary>
    /// <c>BitIncrement</c> / <c>BitDecrement</c>: the next value up (down). NaN stays NaN, +∞ (−∞) stays, −∞ (+∞) goes to
    /// −MaxValue (MaxValue), both zeros go to ±Epsilon; otherwise the bit pattern moves by one, away from zero or toward it.
    /// </summary>
    private static string LowerBitStep(string x, string sort, bool up)
    {
        var (e, s) = SmtFloat.Widths(sort);
        var width = e + s;
        var bits = $"(fp.to_ieee_bv {x})";
        var oneBit = $"(_ bv1 {width})";
        var awayFromZero = $"((_ to_fp {e} {s}) (bvadd {bits} {oneBit}))";
        var towardZero = $"((_ to_fp {e} {s}) (bvsub {bits} {oneBit}))";
        var max = sort == SmtFloat.Single ? SmtFloat.Literal(float.MaxValue) : SmtFloat.Literal(double.MaxValue);
        var epsilon = sort == SmtFloat.Single ? SmtFloat.Literal(float.Epsilon) : SmtFloat.Literal(double.Epsilon);
        var stays = FInf(sort, negative: !up);
        var turns = FInf(sort, negative: up);
        var step = up ? $"(ite (fp.isNegative {x}) {towardZero} {awayFromZero})" : $"(ite (fp.isNegative {x}) {awayFromZero} {towardZero})";
        return $"(ite (or (fp.isNaN {x}) (= {x} {stays})) {x} (ite (= {x} {turns}) {(up ? $"(fp.neg {max})" : max)} " +
               $"(ite (fp.isZero {x}) {(up ? epsilon : $"(fp.neg {epsilon})")} {step})))";
    }

    /// <summary>
    /// <c>ScaleB(x, n)</c>: <c>x * 2^n</c>, rounded once (to nearest, ties to even, subnormals and overflow included). Beyond
    /// ±2200 (±300 for float) every finite non-zero <c>x</c> overflows or rounds to zero, so <c>n</c> is clamped there; the
    /// scaled value is exact in a sort with a wider exponent (the exponent field moves by <c>n</c>), and rounding it to
    /// <paramref name="sort"/> is the one rounding.
    /// </summary>
    private static string LowerScaleB(string x, string n, string sort)
    {
        var single = sort == SmtFloat.Single;
        var (e, s) = SmtFloat.Widths(sort);
        var (wideE, limit) = single ? (10, 300) : (13, 2200);
        string Bv(int v) => $"(_ bv{(uint)v} 32)";
        var clamped = $"(ite (bvsgt {n} {Bv(limit)}) {Bv(limit)} (ite (bvslt {n} {Bv(-limit)}) {Bv(-limit)} {n}))";
        var wide = $"((_ to_fp {wideE} {s}) RNE {x})";
        // x * 2^c in the wide sort is x with c added to its exponent field: the wide exponent range holds every double
        // (float) subnormal as a normal number, and the clamped c keeps the field in range, so no rounding or carry happens.
        // (Added to the bit pattern instead of multiplying, which Z3 bit-blasts as a 53 by 53 bit multiplier.)
        var width = wideE + s;
        var shifted = $"(bvshl ((_ sign_extend {width - 32}) {clamped}) (_ bv{s - 1} {width}))";
        var scaled = $"((_ to_fp {wideE} {s}) (bvadd (fp.to_ieee_bv {wide}) {shifted}))";
        var unchanged = $"(or (fp.isNaN {x}) (fp.isInfinite {x}) (fp.isZero {x}))";
        return $"((_ to_fp {e} {s}) RNE (ite {unchanged} {wide} {scaled}))";
    }

    /// <summary>
    /// <c>ILogB(x)</c>: the exponent of <c>x</c>, <c>floor(log2 |x|)</c>, from its bits (a subnormal's from its leading
    /// one); <c>int.MaxValue</c> for NaN and the infinities, <c>int.MinValue</c> for zero.
    /// </summary>
    private string LowerILogB(string x, string sort, ITypeSymbol intType)
    {
        var (e, s) = SmtFloat.Widths(sort);
        var bias = (1 << (e - 1)) - 1;
        var bits = $"(fp.to_ieee_bv {x})";
        var exponentField = $"((_ extract {e + s - 2} {s - 1}) {bits})";
        var fraction = $"((_ extract {s - 2} 0) {bits})";
        string Bv(int v) => $"(_ bv{(uint)v} 32)";
        // A subnormal is fraction * 2^(1 - bias - (s - 1)): its exponent is that plus the position of its leading one.
        var subnormal = Bv(int.MinValue);
        for (var i = 0; i <= s - 2; i++)
        {
            subnormal = $"(ite (= ((_ extract {i} {i}) {fraction}) #b1) {Bv(1 - bias - (s - 1) + i)} {subnormal})";
        }

        var normal = $"(bvsub ((_ zero_extend {32 - e}) {exponentField}) {Bv(bias)})";
        var bv = $"(ite (or (fp.isNaN {x}) (fp.isInfinite {x})) {Bv(int.MaxValue)} (ite (fp.isZero {x}) {Bv(int.MinValue)} " +
                 $"(ite (fp.isSubnormal {x}) {subnormal} {normal})))";
        return ContractExpressionTranslator.IsBitVecSort(_types.GetSort(intType)) ? bv : FromBitVec(bv, 32, signed: true);
    }

    /// <summary>
    /// <c>Round(x, digits[, mode])</c> with constant digits (0..15 for double, 0..6 for float: .NET 8 to 10 throw above)
    /// and a constant mode. With 0 digits it is <c>Round(x, mode)</c>. Otherwise .NET 8 to 10 compute
    /// <c>Round(x * 10^d, mode) / 10^d</c> (two roundings) and .NET 11 rounds the exact value of <c>x</c>; they differ in
    /// the last digit (<c>Math.Round(18.826, 5, ToPositiveInfinity)</c> is 18.826 on one and 18.82601 on the other), so the
    /// result is a fresh value with what both satisfy: NaN, the infinities and zeros are kept, the sign is kept, and
    /// <c>|r - x| &lt;= u (1 + 2^(1-p)) + 2^(2-p) |x|</c> where <c>u</c> is <c>10^-d</c> (half that for ToEven and
    /// AwayFromZero) and <c>p</c> the precision (53, or 24 for float).
    /// </summary>
    private string? LowerRoundDigits(IInvocationOperation inv, string x, string sort, ITypeSymbol returnType)
    {
        var p = inv.TargetMethod.Parameters;
        IOperation? ArgOf(int i) => inv.Arguments.FirstOrDefault(a => SymbolEqualityComparer.Default.Equals(a.Parameter, p[i]))?.Value;
        var single = sort == SmtFloat.Single;
        if (ArgOf(1)?.ConstantValue is not { HasValue: true, Value: int digits } || digits < 0 || digits > (single ? MaxSingleRoundDigits : MaxDoubleRoundDigits))
            return null;
        var mode = 0;
        if (p.Length == 3)
        {
            if (ArgOf(2)?.ConstantValue is not { HasValue: true, Value: int constantMode })
                return null;
            mode = constantMode;
        }
        var rounding = mode switch { 0 => "RNE", 1 => "RNA", 2 => "RTZ", 3 => "RTN", 4 => "RTP", _ => null };
        if (rounding is null)
            return null;
        if (digits == 0)
            return $"(fp.roundToIntegral {rounding} {x})";

        if (_inQuantifierDepth > 0 || _specSumDepth > 0 || _inSpecQuantifierDepth > 0 || _assertionBinders.Count > 0 || BoundNameToken.IsMatch(x))
        {
            throw new ContractLoweringException(
                $"Round with digits differs between .NET versions and is not modelled inside Spec.ForAll, Spec.Exists, Spec.Sum or a LINQ lambda in '{inv.Syntax}'; round in a local first.");
        }

        var r = BindSsaValue("roundDigits", new SmtTypedTerm(SmtFloat.PositiveZero(sort), returnType), isFreshFreeSymbol: true).Term;
        var facts = RoundDigitsFacts(x, r, sort, digits, mode);
        AssumeModelled($"(and {string.Join(" ", facts)})", PremiseKind.FloatMathFact, $"Round({x}, {digits}) within its bound", Location.None);
        return r;
    }

    /// <summary>
    /// What every runtime's <c>Round(x, digits, mode)</c> result <paramref name="r"/> satisfies, for digits above 0 (see
    /// <see cref="LowerRoundDigits"/>). FloatMathPlatformFactsTests checks them against the runtime it runs on.
    /// </summary>
    internal static List<string> RoundDigitsFacts(string x, string r, string sort, int digits, int mode)
    {
        var single = sort == SmtFloat.Single;
        var zero = SmtFloat.PositiveZero(sort);
        var precision = single ? 24 : 53;
        // u (1 + 2^(1-p)) = num / den, with u = 10^-d or 10^-d / 2.
        var half = mode is 0 or 1;
        var den = BigInteger.Pow(10, digits) * (half ? 2 : 1) * (BigInteger.One << (precision - 1));
        var num = (BigInteger.One << (precision - 1)) + 1;
        // The bound M = u (1 + 2^(1-p)) + 2^(2-p) |x| is stated in the float sort itself, not over the reals (Z3 is slow on
        // fp.to_real): M is rounded up at each step, and the difference is rounded to nearest. Rounding is monotone, so
        // |r - x| <= M implies |RNE(r - x)| <= RNE(M) <= RU(M) <= the bound below: the fact is implied by the real one.
        var (e, sb) = SmtFloat.Widths(sort);
        var unit = $"((_ to_fp {e} {sb}) RTP (/ {num.ToString(CultureInfo.InvariantCulture)}.0 {den.ToString(CultureInfo.InvariantCulture)}.0))";
        var relative = FLit(Math.Pow(2, 2 - precision), sort);
        var bound = $"(fp.add RTP {unit} (fp.mul RTP {relative} (fp.abs {x})))";
        var finite = $"(not (or (fp.isNaN {x}) (fp.isInfinite {x})))";
        return new List<string>
        {
            $"(=> (or (fp.isNaN {x}) (fp.isInfinite {x}) (fp.isZero {x})) (= {r} {x}))",
            $"(=> {finite} (not (or (fp.isNaN {r}) (fp.isInfinite {r}))))",
            $"(=> (fp.gt {x} {zero}) (fp.geq {r} {zero}))",
            $"(=> (fp.lt {x} {zero}) (fp.leq {r} {zero}))",
            $"(=> {finite} (fp.leq (fp.abs (fp.sub RNE {r} {x})) {bound}))",
            // The same bound for x - r (RNE is symmetric, so this is true); stated so that a contract on either difference is quick to prove.
            $"(=> {finite} (fp.leq (fp.abs (fp.sub RNE {x} {r})) {bound}))",
        };
    }
}
