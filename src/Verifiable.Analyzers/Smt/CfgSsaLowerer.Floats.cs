using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// <c>double</c>, <c>float</c> and the rounding of <c>decimal</c> (#127, #143).
/// </summary>
/// <remarks>
/// <para>
/// <c>double</c> and <c>float</c> are IEEE 754 binary64 and binary32 values in Z3's floating-point theory: NaN, the
/// infinities and signed zero exist, every operation is rounded to nearest (ties to even) in its own type, as .NET
/// does on every platform it runs on (SSE: a <c>float</c> operation is rounded to <c>float</c>), and comparisons are
/// IEEE comparisons (false when either side is NaN; <c>-0.0 == 0.0</c>).
/// </para>
/// <para>
/// <c>decimal</c> stays a rational, but the result of <c>+</c>, <c>-</c>, <c>*</c> and <c>/</c> is not the exact result:
/// .NET rounds it to what 96 bits and a scale of at most 28 hold (so <c>1e-20m * 1e-20m</c> is <c>0m</c>,
/// <c>1m / 3m * 3m</c> is not <c>1m</c>, and <c>1e10m + 1e-28m</c> is <c>1e10m</c>, #163). A result of operands of known
/// size and scale (literals, converted integers, values a precondition fixes to <c>d</c> places) that certainly fits is
/// exact (see <see cref="TryGetDecimalShape"/>). Otherwise the result is a fresh value about which only facts that hold
/// for every real value are stated: rounding is monotone (for two results of one operation, and against every decimal,
/// since a decimal is a point of every coarser grid), so the result never crosses zero, an operand, or a decimal the
/// method compares; <c>*</c> and <c>/</c> stay between the floor and the ceiling of the exact result, <c>+</c> and
/// <c>-</c> within 0.5 of it. The same exact result always rounds the same way, so a contract that repeats the code's
/// expression still matches it. See docs/trusted-core.md, and scripts/probes/DecimalRounding, which checks all of this
/// against the runtime.
/// </para>
/// </remarks>
internal sealed partial class CfgSsaLowerer
{
    private const string DecimalHalfUlp28 = "(/ 1.0 20000000000000000000000000000.0)";

    private readonly HashSet<string> _statedFacts = new(StringComparer.Ordinal);

    private bool IsFloatOperand(SmtTypedTerm term) =>
        SmtFloat.IsFloatSort(_types.GetSort(_translator.UnwrapRefinedIfApplicable(term).Type));

    /// <summary>Refuses <c>==</c> or <c>!=</c> on a reference type: a class of this program is named by <c>TryLowerUserEquality</c>, so what reaches the operator is seen as <see langword="object"/>.</summary>
    private static void RefuseReferenceEquality(SmtTypedTerm left, SmtTypedTerm right)
    {
        if (InitializerProjection.UsesReferenceEquality(left.Type) || InitializerProjection.UsesReferenceEquality(right.Type))
        {
            var refType = InitializerProjection.UsesReferenceEquality(left.Type) ? left.Type : right.Type;
            throw new ContractLoweringException(
                $"Equality on '{refType.Name}' cannot be modeled: {StructuralModel.ByReferenceReason(refType)}.");
        }
    }

    /// <summary>
    /// <c>==</c> or <c>!=</c> where a side is a constrained struct over a floating-point type, or null when neither is. Its
    /// <c>==</c> is the compiler's record <c>==</c>, which calls its <c>Equals</c>: that compares <c>Value</c> with
    /// <c>EqualityComparer&lt;double&gt;.Default</c>, so NaN equals NaN (#348). It is not the underlying IEEE <c>==</c>.
    /// </summary>
    private SmtTypedTerm? LowerConstrainedFloatEquality(BinaryOperatorKind kind, SmtTypedTerm left, SmtTypedTerm right)
    {
        if (!IsConstrainedFloatingOperand(left) && !IsConstrainedFloatingOperand(right))
        {
            return null;
        }

        if (!SymbolEqualityComparer.Default.Equals(left.Type, right.Type))
        {
            throw new ContractLoweringException(
                $"Equality of '{left.Type.ToDisplayString()}' and '{right.Type.ToDisplayString()}' cannot be modeled: a constrained struct over a floating-point type is compared by its record ==, which needs both sides of its type.");
        }

        return LowerStructuralEquality(kind, left, right);
    }

    /// <summary>Whether <paramref name="term"/> is a value of a constrained struct (<c>[TypeAlias]</c>, <c>[Refined]</c>) over <see langword="double"/>, <see langword="float"/> or <c>Half</c>.</summary>
    private static bool IsConstrainedFloatingOperand(SmtTypedTerm term) =>
        SmtTypeSystem.TryGetConstrainedUnderlying(term.Type, out var underlying) && SmtFloat.IsFloatingPointType(underlying!);

    private void DeclareOnce(string declaration)
    {
        if (!_decls.Contains(declaration))
        {
            _decls.Add(declaration);
        }
    }

    /// <summary>A binary operator on two operands already converted to the floating-point sort <paramref name="sort"/>.</summary>
    private SmtTypedTerm LowerFloatOperator(BinaryOperatorKind kind, string l, string r, string sort, ITypeSymbol resultType, bool emitObligations)
    {
        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);
        var rne = SmtFloat.Rne;
        return kind switch
        {
            BinaryOperatorKind.Equals => new SmtTypedTerm($"(fp.eq {l} {r})", boolType),
            BinaryOperatorKind.NotEquals => new SmtTypedTerm($"(not (fp.eq {l} {r}))", boolType),
            BinaryOperatorKind.LessThan => new SmtTypedTerm($"(fp.lt {l} {r})", boolType),
            BinaryOperatorKind.LessThanOrEqual => new SmtTypedTerm($"(fp.leq {l} {r})", boolType),
            BinaryOperatorKind.GreaterThan => new SmtTypedTerm($"(fp.gt {l} {r})", boolType),
            BinaryOperatorKind.GreaterThanOrEqual => new SmtTypedTerm($"(fp.geq {l} {r})", boolType),
            BinaryOperatorKind.Add => new SmtTypedTerm($"(fp.add {rne} {l} {r})", resultType),
            BinaryOperatorKind.Subtract => new SmtTypedTerm($"(fp.sub {rne} {l} {r})", resultType),
            BinaryOperatorKind.Multiply => new SmtTypedTerm($"(fp.mul {rne} {l} {r})", resultType),
            // Floating-point division by zero does not throw: it gives an infinity or NaN.
            BinaryOperatorKind.Divide => new SmtTypedTerm($"(fp.div {rne} {l} {r})", resultType),
            BinaryOperatorKind.Remainder => new SmtTypedTerm(FloatRemainder(l, r, sort), resultType),
            _ => throw new ContractLoweringException($"Operator '{kind}' on '{resultType}' is not modeled.")
        };
    }

    /// <summary>
    /// C# <c>%</c> on floating point (the C <c>fmod</c>: exact, with the sign of the dividend). Z3 often answers
    /// unknown for <c>fp.rem</c>, so the result is a function of the operands with the facts fmod has: NaN when the
    /// dividend is NaN or infinite or the divisor is NaN or zero; the dividend when the divisor is infinite; otherwise
    /// below the divisor and at most the dividend in size, with the dividend's sign (a zero result too).
    /// </summary>
    private string FloatRemainder(string l, string r, string sort)
    {
        var function = sort switch { SmtFloat.Single => "ver-fmod-32", SmtFloat.Half => "ver-fmod-16", _ => "ver-fmod-64" };
        DeclareOnce($"(declare-fun {function} ({sort} {sort}) {sort})");
        var rem = $"({function} {l} {r})";
        if (_inQuantifierDepth == 0 && _statedFacts.Add(rem))
        {
            var nan = $"(or (fp.isNaN {l}) (fp.isInfinite {l}) (fp.isNaN {r}) (fp.isZero {r}))";
            var finite = $"(and (fp.lt (fp.abs {rem}) (fp.abs {r})) (fp.leq (fp.abs {rem}) (fp.abs {l})) (= (fp.isNegative {rem}) (fp.isNegative {l})) (not (fp.isNaN {rem})))";
            AssumeModelled(
                $"(ite {nan} (fp.isNaN {rem}) (ite (fp.isInfinite {r}) (= {rem} {l}) {finite}))",
                PremiseKind.FloatRemainder, $"fmod of {l} and {r}", Location.None);
        }
        return rem;
    }

    // ---- decimal rounding ----------------------------------------------------------------------------------------

    /// <summary>
    /// The result of a decimal <c>+</c>, <c>-</c>, <c>*</c> or <c>/</c>: the exact result when it certainly fits (see
    /// <see cref="TryGetDecimalShape"/>), else the exact result rounded as .NET rounds it (see the remarks).
    /// </summary>
    private string DecimalResult(BinaryOperatorKind kind, string l, string r, Location loc)
    {
        var limit = BigInteger.One << 96;
        if (kind is BinaryOperatorKind.Add or BinaryOperatorKind.Subtract)
        {
            var sum = $"({(kind == BinaryOperatorKind.Add ? "+" : "-")} {l} {r})";
            if (TryGetDecimalShape(l, out var ss, out var sb) && TryGetDecimalShape(r, out var ts, out var tb) &&
                (sb + tb) * BigInteger.Pow(10, Math.Max(ss, ts)) < limit)
            {
                // Both are multiples of 10^-s (s the larger scale), so the exact result is too, and at that scale its
                // digits fit 96 bits: it is a decimal, and .NET returns it unrounded.
                RecordDecimalShape(sum, Math.Max(ss, ts), sb + tb);
                return WithResultInterval(kind, l, r, sum);
            }
            // a - b never crosses a or -b; a + b never crosses a or b.
            var addend = kind == BinaryOperatorKind.Add ? r : $"(- {r})";
            if (kind == BinaryOperatorKind.Add) PropagateDecimalShape(r, addend);
            else PropagateDecimalNegation(r, addend);
            return WithResultInterval(kind, l, r, DecimalRounded("ver-dec-add", sum, new[] { l, addend }, loc), sum);
        }

        var exact = kind == BinaryOperatorKind.Multiply ? $"(* {l} {r})" : $"(/ {l} {r})";
        StateProductEnvelope(kind, l, r, exact);
        if (kind == BinaryOperatorKind.Multiply &&
            TryGetDecimalShape(l, out var ls, out var lb) && TryGetDecimalShape(r, out var rs, out var rb) &&
            ls + rs <= 28 && lb * rb * BigInteger.Pow(10, ls + rs) < limit)
        {
            // The product has at most ls + rs decimal places, and at that scale its digits fit 96 bits: it is exact.
            RecordDecimalShape(exact, ls + rs, lb * rb);
            return WithResultInterval(kind, l, r, exact);
        }
        return WithResultInterval(kind, l, r,
            DecimalRounded(kind == BinaryOperatorKind.Multiply ? "ver-dec-mul" : "ver-dec-div", exact, new[] { l, r }, loc), exact);
    }

    /// <summary>
    /// Records the bounds of <c>l op r</c> on its result, when the operands' bounds are known (#228). For a rounded
    /// result it also states how far rounding can move it: .NET rounds the exact result correctly to the most digits
    /// that fit 96 bits at a scale of at most 28, so it is never more than <c>10^-28 / 2</c> (scale 28) or a
    /// <c>2^96 / 10</c>-th of its size (a smaller scale) away: with <c>10^(k-1) &lt; M + 1 &lt;= 10^k</c> it keeps at least
    /// <c>28 - k</c> places, so it is within <c>10^k / (2 * 10^28) &lt; (M + 1) / (2 * 10^27)</c> of an exact result of size at
    /// most <c>M</c>. The fact states <c>(M + 1) / 10^27</c>, twice that; scripts/probes/DecimalRounding checks the half. The bound is a constant, so the fact is linear. It is what lets a
    /// rounded <c>total * weight / totalWeight</c> stay below <c>total</c> after rounding to cents.
    /// </summary>
    private string WithResultInterval(BinaryOperatorKind kind, string l, string r, string result, string? exact = null)
    {
        if (!TryGetDecimalResultInterval(kind, l, r, out var lo, out var hi)) return result;
        RecordDecimalInterval(result, lo, hi);
        if (exact is not null && _inQuantifierDepth == 0 && _assertionBinders.Count == 0 && !BoundNameToken.IsMatch(result) &&
            _statedFacts.Add("dec-error|" + result))
        {
            var slack = BigInteger.Max(BigInteger.Abs(lo), BigInteger.Abs(hi)) + 1;
            var delta = $"(/ {slack.ToString(CultureInfo.InvariantCulture)}.0 {DecimalErrorDenominator})";
            // Under the operands' boxes, which give the result's bounds (see DecimalBoxes).
            TryGetDecimalInterval(l, out var ll, out var lh);
            TryGetDecimalInterval(r, out var rl, out var rh);
            AssumeModelled($"(=> {DecimalBoxes((l, ll, lh), (r, rl, rh))} (and (<= (- {exact} {delta}) {result}) (<= {result} (+ {exact} {delta}))))",
                PremiseKind.DecimalRounding, "how far .NET can round a decimal result", Location.None);
        }
        return result;
    }

    /// <summary>
    /// Linear facts about the exact product <c>l * r</c> (or quotient <c>l / r</c>) of two bounded non-constant decimals,
    /// so that Z3 need not reason about the product itself (#228). For <c>x</c> in <c>[a, b]</c> and <c>y</c> in
    /// <c>[c, d]</c>, <c>(x - a)(y - c) &gt;= 0</c> and its three companions give
    /// <c>x*y &gt;= a*y + c*x - a*c</c>, and so on (McCormick's envelope): with <c>rate</c> in <c>[0, 1]</c> and
    /// <c>price &gt;= 0</c>, <c>price * rate &lt;= price</c>. A quotient <c>q = x / y</c> with <c>y</c> of one sign is
    /// the product <c>q * y = x</c>, with <c>q</c> within the bounds of the quotient. Every operand value the method
    /// can see is within its bounds (see <see cref="TryGetDecimalInterval"/>), so the facts hold.
    /// </summary>
    private void StateProductEnvelope(BinaryOperatorKind kind, string l, string r, string exact)
    {
        if (_inQuantifierDepth > 0 || _assertionBinders.Count > 0 || BoundNameToken.IsMatch(exact) ||
            TryParseSignedNumeral(l, out _, out _) || TryParseSignedNumeral(r, out _, out _) ||
            !TryGetDecimalInterval(l, out var ll, out var lh) || !TryGetDecimalInterval(r, out var rl, out var rh) ||
            !_statedFacts.Add("dec-envelope|" + exact))
        {
            return;
        }

        string x, y, product;
        BigInteger xl, xh, yl, yh;
        if (kind == BinaryOperatorKind.Multiply)
        {
            (x, xl, xh, y, yl, yh, product) = (l, ll, lh, r, rl, rh, exact);
        }
        else if (kind == BinaryOperatorKind.Divide && TryGetDecimalResultInterval(kind, l, r, out var ql, out var qh))
        {
            (x, xl, xh, y, yl, yh, product) = (exact, ql, qh, r, rl, rh, l);
        }
        else
        {
            return;
        }

        string Side(BigInteger xb, BigInteger yb) => $"(- (+ (* {DecimalBound(xb)} {y}) (* {DecimalBound(yb)} {x})) {DecimalBound(xb * yb)})";
        AssumeModelled(
            $"(=> {DecimalBoxes((l, ll, lh), (r, rl, rh))} " +
            $"(and (>= {product} {Side(xl, yl)}) (>= {product} {Side(xh, yh)}) (<= {product} {Side(xh, yl)}) (<= {product} {Side(xl, yh)})))",
            PremiseKind.DecimalRounding, "the bounds of an exact decimal product or quotient", Location.None);
    }

    /// <summary>An integer bound as a real numeral.</summary>
    private static string DecimalBound(BigInteger v) =>
        v.Sign < 0 ? $"(- {BigInteger.Negate(v).ToString(CultureInfo.InvariantCulture)}.0)" : $"{v.ToString(CultureInfo.InvariantCulture)}.0";

    /// <summary>
    /// <c>lo &lt;= term &lt;= hi</c> for each box. A fact stated for every path (an envelope, a rounding error bound) is
    /// stated under the boxes of the operands it was built from: a bound the analyzer knows can hold only where the
    /// value was computed (<c>(decimal)checked((int)l)</c> has the term of the <c>long</c> <c>l</c>, within the range
    /// of <c>int</c> only where the conversion did not throw), and stated bare it would bound the operand on every
    /// path, also where the conversion never runs (review of #242).
    /// </summary>
    private static string DecimalBoxes(params (string Term, BigInteger Lo, BigInteger Hi)[] boxes) =>
        "(and " + string.Join(" ", boxes.Select(b => $"(<= {DecimalBound(b.Lo)} {b.Term}) (<= {b.Term} {DecimalBound(b.Hi)})")) + ")";

    /// <summary>
    /// A decimal comparison <c>l op r</c>. When both sides are multiples of <c>10^-s</c> (known shapes), nothing lies
    /// strictly between two neighbours of that grid, so <c>l &lt;= r</c> is the same as <c>l &lt; r + 10^-s</c> and
    /// <c>l &lt; r</c> as <c>l + 10^-s &lt;= r</c> (#228). The comparison is written as the disjunction of both forms,
    /// equivalent on the grid: negated (a goal), Z3 sees both <c>l &gt; r</c> and the gap <c>l &gt;= r + 10^-s</c>. Without the
    /// gap Z3 gave up on <c>decimal.Round(price * rate, 2) &lt;= price</c> for a price in cents, because it could not find
    /// that two amounts in cents that differ differ by a cent; without the plain form it gave up on
    /// <c>decimal.Floor(x) &gt; x - 1m</c>, which needs no grid at all.
    /// </summary>
    private string DecimalComparison(string op, string l, string r) =>
        DecimalGapComparison(op, l, r) is { } gapped ? $"(or ({op} {l} {r}) {gapped})" : $"({op} {l} {r})";

    /// <summary>The gap form of <c>l op r</c> (see <see cref="DecimalComparison"/>), or null when a side has no known grid.</summary>
    private string? DecimalGapComparison(string op, string l, string r)
    {
        if (!TryGetDecimalShape(l, out var ls, out _) || !TryGetDecimalShape(r, out var rs, out _) ||
            TryParseSignedNumeral(l, out _, out _) && TryParseSignedNumeral(r, out _, out _))
        {
            return null;
        }
        var gap = DecimalGap(Math.Max(ls, rs));
        return op switch
        {
            "<=" => $"(< {l} (+ {r} {gap}))",
            "<" => $"(<= (+ {l} {gap}) {r})",
            ">=" => $"(< {r} (+ {l} {gap}))",
            ">" => $"(<= (+ {r} {gap}) {l})",
            _ => null,
        };
    }

    /// <summary><c>10^-scale</c>, written as no decimal literal is (a literal's numerator has no <c>.0</c>).</summary>
    private static string DecimalGap(int scale) =>
        $"(/ 1.0 {BigInteger.Pow(10, scale).ToString(CultureInfo.InvariantCulture)}.0)";

    /// <summary>10^27: a rounded decimal result of size at most M is within (M + 1) / 10^27 of the exact result.</summary>
    private const string DecimalErrorDenominator = "1000000000000000000000000000.0";

    /// <summary>
    /// What is known of a decimal term without the solver: a multiple of <c>10^-Scale</c>, and at most <c>Bound</c> in
    /// size. Known for literals, converted integers, the exact + - * of those, rounding them, exact decimal sums, and
    /// values a precondition fixes (see <see cref="RecordDecimalShapesFromPremise"/>).
    /// </summary>
    private readonly Dictionary<string, (int Scale, BigInteger Bound)> _decimalShapes = new(StringComparer.Ordinal);

    private bool TryGetDecimalShape(string term, out int scale, out BigInteger bound)
    {
        if (!TryGetDecimalShapeCore(term, 0, out scale, out bound)) return false;
        // Bounds known for the term (from a precondition, say) can be tighter than the shape's (#228).
        if (TryGetDecimalInterval(term, out var lo, out var hi))
            bound = BigInteger.Min(bound, BigInteger.Max(BigInteger.Abs(lo), BigInteger.Abs(hi)));
        return true;
    }

    private bool TryGetDecimalShapeCore(string term, int depth, out int scale, out BigInteger bound)
    {
        if (_decimalShapes.TryGetValue(term, out var shape))
        {
            (scale, bound) = shape;
            return true;
        }
        // A constant written as the translation writes decimals (the 1 of x++, for example): 12.0, (/ 1234 100), (- ...).
        if (TryParseDecimalConstantShape(term, out scale, out bound)) return true;

        // An ite (a ?:, a merge of branches, Math.Min, Max, Abs, Clamp) is one of its two sides, and a negation has its
        // operand's shape (#228).
        if (depth < 8 && SplitSmtApplication(term) is { } parts)
        {
            if (parts.Count == 2 && parts[0] == "-") return TryGetDecimalShapeCore(parts[1], depth + 1, out scale, out bound);
            if (parts.Count == 4 && parts[0] == "ite" &&
                TryGetDecimalShapeCore(parts[2], depth + 1, out var ts, out var tb) &&
                TryGetDecimalShapeCore(parts[3], depth + 1, out var es, out var eb))
            {
                (scale, bound) = (Math.Max(ts, es), BigInteger.Max(tb, eb));
                return true;
            }
        }
        return false;
    }

    private void RecordDecimalShape(string term, int scale, BigInteger bound)
    {
        if (scale <= 28)
            _decimalShapes[term] = (scale, bound);
    }

    /// <summary>A decimal constant: its scale, and its size rounded up.</summary>
    private void RecordDecimalLiteralShape(string term, decimal value)
    {
        var scale = (decimal.GetBits(value)[3] >> 16) & 0xFF;
        RecordDecimalShape(term, scale, new BigInteger(decimal.Ceiling(Math.Abs(value))));
    }

    /// <summary>An integer of <paramref name="source"/>'s type converted to decimal: scale 0, within the type's range.</summary>
    private void RecordConvertedIntegerShape(string term, ITypeSymbol source)
    {
        if (TryGetIntegralBounds(source, out var min, out var max, out _, out _))
            RecordDecimalShape(term, 0, BigInteger.Max(BigInteger.Abs(min), BigInteger.Abs(max)));
    }

    /// <summary>The <c>decimal.Round(x, d)</c> (and Truncate, Floor, Ceiling) terms made so far: their argument and <c>d</c>.</summary>
    private readonly Dictionary<string, (string Argument, int Digits)> _roundingGrids = new(StringComparer.Ordinal);

    /// <summary>
    /// Shapes and bounds that a precondition or a type's <c>IsValid</c> gives (#163, #228). An unguarded
    /// <c>Spec.Requires</c> holds on every path of the method, and an assumed <c>IsValid</c> wherever its value is read,
    /// so what their top-level conjuncts say holds everywhere the term is evaluated. A term compared with constants on
    /// both sides (or with a term that is) gets those bounds (see <see cref="TryGetDecimalInterval"/>); when a conjunct
    /// also says that <c>x</c> has <c>d</c> decimal places (<c>decimal.Round(x, d) == x</c>, in either order, also
    /// through an inlined helper) and <c>x</c> is bounded, <c>x</c> is a multiple of <c>10^-d</c> within its bounds.
    /// That is the usual way to say that an amount is money, and it keeps sums of such amounts exact.
    /// </summary>
    private void RecordDecimalShapesFromPremise(string formula)
    {
        var conjuncts = new List<string>();
        FlattenConjunction(formula, conjuncts);
        var grids = new Dictionary<string, int>(StringComparer.Ordinal);
        var relations = new List<(string Smaller, string Larger)>();
        foreach (var conjunct in conjuncts)
        {
            var parts = SplitSmtApplication(conjunct);
            if (parts is not { Count: 3 }) continue;
            // A comparison of two grid values, written with its gap form (see DecimalComparison): the plain form holds.
            if (parts[0] == "or" && SplitSmtApplication(parts[1]) is { Count: 3 } plain &&
                DecimalGapComparison(plain[0], plain[1], plain[2]) == parts[2])
            {
                parts = plain;
            }
            var (op, left, right) = (parts[0], parts[1], parts[2]);
            if (op == "=")
            {
                if (_roundingGrids.TryGetValue(left, out var lg) && lg.Argument == right) grids[right] = lg.Digits;
                else if (_roundingGrids.TryGetValue(right, out var rg) && rg.Argument == left) grids[left] = rg.Digits;
                continue;
            }
            if (op is not ("<=" or "<" or ">=" or ">")) continue;
            // x <= y and y >= x: x is the smaller (a strict comparison is a weaker bound that still holds).
            var (smaller, larger) = op is "<=" or "<" ? (left, right) : (right, left);
            if (BoundNameToken.IsMatch(smaller) || BoundNameToken.IsMatch(larger)) continue;
            if (TryParseSignedNumeral(larger, out _, out var hi) && !TryParseSignedNumeral(smaller, out _, out _))
                RecordDecimalInterval(smaller, null, hi);
            else if (TryParseSignedNumeral(smaller, out var lo, out _) && !TryParseSignedNumeral(larger, out _, out _))
                RecordDecimalInterval(larger, lo, null);
            else
                relations.Add((smaller, larger));
        }

        // x <= y, with y bounded above, bounds x above (and y below by x's lower bound). Twice, so the order of the
        // conjuncts does not matter for a chain of two.
        for (var pass = 0; pass < 2; pass++)
        {
            foreach (var (smaller, larger) in relations)
            {
                if (TryGetDecimalInterval(larger, out _, out var hi)) RecordDecimalInterval(smaller, null, hi);
                if (TryGetDecimalInterval(smaller, out var lo, out _)) RecordDecimalInterval(larger, lo, null);
            }
        }

        foreach (var pair in grids)
        {
            if (!BoundNameToken.IsMatch(pair.Key) && TryGetDecimalInterval(pair.Key, out var lo, out var hi))
            {
                RecordDecimalShape(pair.Key, pair.Value, BigInteger.Max(BigInteger.Abs(lo), BigInteger.Abs(hi)));
            }
        }
    }

    // ---- decimal bounds (#228) -------------------------------------------------------------------------------------

    /// <summary>
    /// Integer bounds of a decimal (or integer) term: <c>Lo &lt;= value &lt;= Hi</c> wherever the term is evaluated at
    /// run time. A half-known bound (only one side seen so far) has the other side null. Known for terms that a
    /// precondition or an <c>IsValid</c> bounds, and for the results of decimal arithmetic and rounding on bounded
    /// operands (see <see cref="DecimalResult"/>). Used to decide that a later step is exact (see
    /// <see cref="TryGetDecimalShape"/>), and for the error bound and product envelope of a rounded step.
    /// </summary>
    private readonly Dictionary<string, (BigInteger? Lo, BigInteger? Hi)> _decimalIntervals = new(StringComparer.Ordinal);

    private static readonly BigInteger DecimalTwo96 = BigInteger.One << 96;

    /// <summary>Adds what is known of <paramref name="term"/>'s bounds; both sides of what was known before stay known.</summary>
    private void RecordDecimalInterval(string term, BigInteger? lo, BigInteger? hi)
    {
        if (BoundNameToken.IsMatch(term)) return;
        _decimalIntervals.TryGetValue(term, out var known);
        var newLo = known.Lo is { } kl && (lo is null || kl > lo) ? kl : lo;
        var newHi = known.Hi is { } kh && (hi is null || kh < hi) ? kh : hi;
        // Contradictory premises: every path is infeasible, and nothing is gained by recording them.
        if (newLo is { } l && newHi is { } h && l > h) return;
        _decimalIntervals[term] = (newLo, newHi);
    }

    /// <summary>
    /// The integer bounds of <paramref name="term"/>, both sides, or false: recorded bounds, a known shape, a constant,
    /// a negation, an integer converted to decimal, and the two sides of an <c>ite</c> (a <c>?:</c>, a merge of
    /// branches, <c>Math.Min</c>, <c>Max</c>, <c>Abs</c> and <c>Clamp</c>). Bounds at or beyond 2^96 in size are not
    /// returned: no decimal operation that does not throw has such operands.
    /// </summary>
    private bool TryGetDecimalInterval(string term, out BigInteger lo, out BigInteger hi) =>
        TryGetDecimalIntervalCore(term, 0, out lo, out hi);

    private bool TryGetDecimalIntervalCore(string term, int depth, out BigInteger lo, out BigInteger hi)
    {
        lo = hi = BigInteger.Zero;
        BigInteger? l = null, h = null;
        void Meet(BigInteger a, BigInteger b)
        {
            if (l is null || a > l) l = a;
            if (h is null || b < h) h = b;
        }

        if (_decimalIntervals.TryGetValue(term, out var known))
        {
            l = known.Lo;
            h = known.Hi;
        }
        if (_decimalShapes.TryGetValue(term, out var shape)) Meet(-shape.Bound, shape.Bound);
        if (TryParseSignedNumeral(term, out var cl, out var ch)) Meet(cl, ch);
        else if (depth < 8 && SplitSmtApplication(term) is { } parts)
        {
            if (parts.Count == 2 && parts[0] == "-" && TryGetDecimalIntervalCore(parts[1], depth + 1, out var nl, out var nh))
                Meet(-nh, -nl);
            else if (parts.Count == 2 && parts[0] == "to_real" && TryGetDecimalIntervalCore(parts[1], depth + 1, out var il, out var ih))
                Meet(il, ih);
            else if (parts.Count == 4 && parts[0] == "ite" &&
                     TryGetDecimalIntervalCore(parts[2], depth + 1, out var tl, out var th) &&
                     TryGetDecimalIntervalCore(parts[3], depth + 1, out var el, out var eh))
                Meet(BigInteger.Min(tl, el), BigInteger.Max(th, eh));
        }

        if (l is not { } lv || h is not { } hv || lv > hv || -lv >= DecimalTwo96 || hv >= DecimalTwo96) return false;
        (lo, hi) = (lv, hv);
        return true;
    }

    /// <summary>
    /// The bounds of the exact result of <c>l op r</c> (op <c>+ - * /</c>), from the operands' bounds, or false. A
    /// decimal operation rounds its exact result to a decimal, rounding is monotone, and an integer below 2^96 in size is
    /// a decimal, so the rounded result has the same integer bounds (or the operation throws).
    /// </summary>
    private bool TryGetDecimalResultInterval(BinaryOperatorKind kind, string l, string r, out BigInteger lo, out BigInteger hi)
    {
        lo = hi = BigInteger.Zero;
        if (!TryGetDecimalInterval(l, out var al, out var ah) || !TryGetDecimalInterval(r, out var bl, out var bh)) return false;
        switch (kind)
        {
            case BinaryOperatorKind.Add:
                (lo, hi) = (al + bl, ah + bh);
                return true;
            case BinaryOperatorKind.Subtract:
                (lo, hi) = (al - bh, ah - bl);
                return true;
            case BinaryOperatorKind.Multiply:
            {
                var corners = new[] { al * bl, al * bh, ah * bl, ah * bh };
                (lo, hi) = (corners.Min(), corners.Max());
                return true;
            }
            case BinaryOperatorKind.Divide when bl.Sign > 0 || bh.Sign < 0:
            {
                // The divisor keeps one sign, so the quotient is monotone in each operand: its extremes are at corners.
                var corners = new[] { (al, bl), (al, bh), (ah, bl), (ah, bh) };
                lo = corners.Select(c => FloorDivSigned(c.Item1, c.Item2)).Min();
                hi = corners.Select(c => -FloorDivSigned(-c.Item1, c.Item2)).Max();
                return true;
            }
            default:
                return false;
        }
    }

    /// <summary>
    /// Whether the operands' bounds put the exact result of <c>l op r</c> within decimal's range, so that the operation
    /// cannot throw <c>OverflowException</c> and needs no solver call (#228). A product of two bounded variables is
    /// nonlinear, and Z3 often gave up on its range.
    /// </summary>
    private bool DecimalResultCertainlyFits(BinaryOperatorKind kind, string l, string r) =>
        TryGetDecimalResultInterval(kind, l, r, out var lo, out var hi) && -lo < DecimalTwo96 && hi < DecimalTwo96;

    /// <summary>The floor of <paramref name="a"/> / <paramref name="b"/> (<paramref name="b"/> non-zero).</summary>
    private static BigInteger FloorDivSigned(BigInteger a, BigInteger b)
    {
        var q = BigInteger.DivRem(a, b, out var rem);
        return !rem.IsZero && (rem.Sign < 0) != (b.Sign < 0) ? q - 1 : q;
    }

    /// <summary>
    /// A constant as the translation writes it (<c>12</c>, <c>12.0</c>, <c>12.5</c>, <c>(/ 1234 100)</c>, <c>(- ...)</c>,
    /// for decimals and integers): the integers just below and just above it.
    /// </summary>
    private static bool TryParseSignedNumeral(string term, out BigInteger floor, out BigInteger ceiling)
    {
        floor = ceiling = BigInteger.Zero;
        var parts = SplitSmtApplication(term);
        if (parts is { Count: 2 } && parts[0] == "-")
        {
            if (!TryParseSignedNumeral(parts[1], out var f, out var c)) return false;
            (floor, ceiling) = (-c, -f);
            return true;
        }
        if (parts is { Count: 3 } && parts[0] == "/" &&
            TryParseExactNatural(parts[1], out var num) && TryParseExactNatural(parts[2], out var den) && !den.IsZero)
        {
            floor = BigInteger.DivRem(num, den, out var rem);
            ceiling = floor + (rem.IsZero ? 0 : 1);
            return true;
        }
        if (parts is not null || !TryParseNaturalNumeral(term, out ceiling)) return false;
        var dot = term.IndexOf('.');
        floor = dot >= 0 && term.Substring(dot + 1).Any(ch => ch != '0') ? ceiling - 1 : ceiling;
        return true;
    }

    /// <summary><c>123</c> or <c>123.0</c> (an integer numeral, nothing after the point but zeros).</summary>
    private static bool TryParseExactNatural(string text, out BigInteger value)
    {
        value = BigInteger.Zero;
        var dot = text.IndexOf('.');
        if (dot >= 0 && text.Substring(dot + 1).Any(ch => ch != '0')) return false;
        return TryParseNaturalNumeral(text, out value);
    }

    private static void FlattenConjunction(string formula, List<string> into)
    {
        var parts = SplitSmtApplication(formula);
        if (parts is { Count: > 0 } && parts[0] == "and")
        {
            foreach (var part in parts.Skip(1)) FlattenConjunction(part, into);
        }
        else
        {
            into.Add(formula);
        }
    }

    /// <summary>The head and arguments of an SMT application <c>(f a b ...)</c>, or null.</summary>
    private static List<string>? SplitSmtApplication(string term)
    {
        if (term.Length < 2 || term[0] != '(' || term[term.Length - 1] != ')') return null;
        var parts = new List<string>();
        var i = 1;
        while (i < term.Length - 1)
        {
            if (char.IsWhiteSpace(term[i])) { i++; continue; }
            var form = ReadSmtForm(term, i);
            if (form is null) return null;
            parts.Add(form);
            i += form.Length;
        }
        return parts;
    }

    private static bool TryParseDecimalConstantShape(string term, out int scale, out BigInteger bound)
    {
        scale = 0;
        bound = BigInteger.Zero;
        var parts = SplitSmtApplication(term);
        if (parts is { Count: 2 } && parts[0] == "-") return TryParseDecimalConstantShape(parts[1], out scale, out bound);
        if (parts is { Count: 3 } && parts[0] == "/" && TryParseNaturalNumeral(parts[1], out bound) && !parts[1].Contains('.') &&
            parts[2].Length > 1 && parts[2][0] == '1' && parts[2].Skip(1).All(ch => ch == '0') && parts[2].Length - 1 <= 28)
        {
            scale = parts[2].Length - 1;
            bound = BigInteger.DivRem(bound, BigInteger.Pow(10, scale), out var rem) + (rem.IsZero ? 0 : 1);
            return true;
        }
        return term.EndsWith(".0", StringComparison.Ordinal) && TryParseNaturalNumeral(term, out bound);
    }

    /// <summary>A decimal constant as the translation writes it (<c>12.0</c>, <c>(/ 1234 100)</c>, <c>(- ...)</c>): its size, rounded up.</summary>
    private static bool TryParseDecimalNumeral(string term, out BigInteger ceilingOfSize)
    {
        ceilingOfSize = BigInteger.Zero;
        var parts = SplitSmtApplication(term);
        if (parts is { Count: 2 } && parts[0] == "-") return TryParseDecimalNumeral(parts[1], out ceilingOfSize);
        if (parts is { Count: 3 } && parts[0] == "/" &&
            TryParseNaturalNumeral(parts[1], out var num) && TryParseNaturalNumeral(parts[2], out var den) && !den.IsZero)
        {
            ceilingOfSize = BigInteger.DivRem(num, den, out var rem) + (rem.IsZero ? 0 : 1);
            return true;
        }
        return TryParseNaturalNumeral(term, out ceilingOfSize);
    }

    /// <summary><c>123</c>, <c>123.0</c> or <c>123.45</c> (rounded up).</summary>
    private static bool TryParseNaturalNumeral(string text, out BigInteger ceiling)
    {
        ceiling = BigInteger.Zero;
        var dot = text.IndexOf('.');
        var whole = dot < 0 ? text : text.Substring(0, dot);
        var fraction = dot < 0 ? "" : text.Substring(dot + 1);
        if (whole.Length == 0 || !whole.All(char.IsDigit) || !fraction.All(char.IsDigit)) return false;
        ceiling = BigInteger.Parse(whole, CultureInfo.InvariantCulture) + (fraction.Any(ch => ch != '0') ? 1 : 0);
        return true;
    }

    /// <summary>Records that <paramref name="derived"/> holds the same decimal as <paramref name="source"/> (an SSA name bound to it).</summary>
    private void PropagateDecimalShape(string source, string derived)
    {
        if (TryGetDecimalShape(source, out var scale, out var bound))
            _decimalShapes[derived] = (scale, bound);
        if (TryGetDecimalInterval(source, out var lo, out var hi))
            RecordDecimalInterval(derived, lo, hi);
    }

    /// <summary>
    /// Records that <paramref name="negated"/> is <c>-<paramref name="source"/></c>: the same shape (scale and magnitude
    /// bound are symmetric), and the source's interval mirrored, <c>[-hi, -lo]</c>. Copying the interval unmirrored, as
    /// for a name, gave <c>-b</c> the bounds of <c>b</c> and proved false claims (review of #242).
    /// </summary>
    private void PropagateDecimalNegation(string source, string negated)
    {
        if (TryGetDecimalShape(source, out var scale, out var bound))
            _decimalShapes[negated] = (scale, bound);
        if (TryGetDecimalInterval(source, out var lo, out var hi))
            RecordDecimalInterval(negated, -hi, -lo);
    }

    /// <summary>
    /// A name bound to a constructed value (<c>new Money(a + b)</c>): each decimal field read from the name holds the
    /// decimal given to the constructor, with its shape and bounds (#228). A name for such a name holds the same.
    /// </summary>
    private void PropagateDecimalFieldShapes(string valueTerm, ITypeSymbol type, string name)
    {
        if (!_types.TryGetComposite(type, out var comp) || comp is null || comp.Cases.Count > 0)
        {
            return;
        }

        var given = SplitSmtApplication(valueTerm) is { } parts && parts.Count == comp.Fields.Count + 1 && parts[0] == comp.ConstructorName ? parts : null;
        for (var i = 0; i < comp.Fields.Count; i++)
        {
            var read = comp.Fields[i].AccessorName;
            if (_types.GetSort(comp.Fields[i].Type) == "Real")
                PropagateDecimalShape(given is null ? Applied(read, valueTerm) : given[i + 1], $"({read} {name})");
        }
    }

    /// <summary>The ground rounded results made so far, by rounding function: their exact value and their constant.</summary>
    private readonly Dictionary<string, List<(string Exact, string Rounded)>> _roundedTerms = new(StringComparer.Ordinal);

    /// <summary>The constant that holds each ground rounded result, by function and exact value.</summary>
    private readonly Dictionary<string, string> _roundedConstants = new(StringComparer.Ordinal);

    /// <summary>Rounding functions also used where a bound variable is in scope (see <see cref="DecimalRounded"/>).</summary>
    private readonly HashSet<string> _linkedRoundings = new(StringComparer.Ordinal);

    /// <summary>Links not yet stated, because they were found where no ground fact can be added.</summary>
    private readonly List<string> _pendingRoundingLinks = new();

    private int _roundedCounter;

    /// <summary>
    /// The rounding of <paramref name="exact"/> by <paramref name="function"/>. Outside quantifiers it is a fresh
    /// constant, one per function and exact value, with the facts every real rounding satisfies: Z3 decides far more
    /// easily about a constant than about an uninterpreted function application (it gave up on the vacuity check of
    /// samples, and on simple money sums). Two results of one function are monotone in their exact values (so equal
    /// exact values give equal results). Inside a quantifier, or in a Spec.Sum definition, the value is the function
    /// applied to the exact value, and from then on every constant of that function is stated equal to its
    /// application, so a contract that repeats the code's expression still matches it.
    /// </summary>
    private string DecimalRounded(string function, string exact, IReadOnlyList<string> gridPoints, Location loc)
    {
        if (_inQuantifierDepth > 0 || _assertionBinders.Count > 0 || BoundNameToken.IsMatch(exact))
        {
            LinkRounding(function);
            return DecimalRoundingTerm(function, exact);
        }

        var key = function + "|" + exact;
        if (_roundedConstants.TryGetValue(key, out var known) && _decls.Contains($"(declare-const {known} Real)"))
        {
            return known;
        }

        var rounded = $"dec-rnd-{++_roundedCounter}";
        _decls.Add($"(declare-const {rounded} Real)");
        _roundedConstants[key] = rounded;

        // The floor and the ceiling (to_int) make Z3 slow in loops and in the vacuity check, so a sum or difference
        // is related to the compared decimals instead (see RecordDecimalPoint).
        var isSum = function == "ver-dec-add";
        var facts = new List<string> { DecimalRoundingFacts(exact, rounded, gridPoints, integerBounds: !isSum) };
        var rounding = new PointRounding(exact, rounded, isSum ? gridPoints.ToArray() : Array.Empty<string>());
        foreach (var point in _decimalPoints)
        {
            facts.AddRange(DecimalPointFacts(rounding, point));
        }
        _pointRoundings.Add(rounding);

        // Monotone: a larger exact result never rounds to a smaller one (for the other results of the same operation);
        // beyond the first 16, only equal exact results give equal results.
        if (!_roundedTerms.TryGetValue(function, out var earlier))
        {
            earlier = new List<(string, string)>();
            _roundedTerms[function] = earlier;
        }
        for (var i = 0; i < earlier.Count; i++)
        {
            var (otherExact, otherRounded) = earlier[i];
            if (i < 16)
            {
                facts.Add($"(=> (<= {exact} {otherExact}) (<= {rounded} {otherRounded}))");
                facts.Add($"(=> (<= {otherExact} {exact}) (<= {otherRounded} {rounded}))");
            }
            else
            {
                facts.Add($"(=> (= {exact} {otherExact}) (= {rounded} {otherRounded}))");
            }
        }
        earlier.Add((exact, rounded));
        if (_linkedRoundings.Contains(function))
        {
            facts.Add($"(= {rounded} {DecimalRoundingTerm(function, exact)})");
        }
        AssumeModelled($"(and {string.Join(" ", facts)})", PremiseKind.DecimalRounding, "how .NET rounds a decimal result", loc);
        return rounded;
    }

    /// <summary>From now on each constant of <paramref name="function"/> is its application; the earlier ones too, as soon as a ground fact can be stated.</summary>
    private void LinkRounding(string function)
    {
        if (!_linkedRoundings.Add(function) || !_roundedTerms.TryGetValue(function, out var earlier)) return;
        foreach (var (exact, rounded) in earlier)
        {
            _pendingRoundingLinks.Add($"(= {rounded} {DecimalRoundingTerm(function, exact)})");
        }
    }

    /// <summary>States the pending links (called by <c>AddAssertion</c> at the top level).</summary>
    private void FlushRoundingLinks()
    {
        if (_pendingRoundingLinks.Count == 0 || _inQuantifierDepth > 0 || _assertionBinders.Count > 0) return;
        var links = _pendingRoundingLinks.ToArray();
        _pendingRoundingLinks.Clear();
        foreach (var link in links)
        {
            AssumeModelled(link, PremiseKind.DecimalRounding, "a rounded result is its rounding function's value", Location.None);
        }
    }

    /// <summary><c>(function exact)</c>, the rounding function declared.</summary>
    private string DecimalRoundingTerm(string function, string exact)
    {
        DeclareOnce($"(declare-fun {function} (Real) Real)");
        return $"({function} {exact})";
    }

    /// <summary>The facts every rounding of <paramref name="exact"/> to a decimal satisfies (see the remarks).</summary>
    private static string DecimalRoundingFacts(string exact, string rounded, IReadOnlyList<string> gridPoints, bool integerBounds)
    {
        var facts = new List<string>();
        // Rounding is monotone and a decimal value is a point of every coarser grid, so the result never crosses a decimal.
        foreach (var point in new[] { "0.0" }.Concat(gridPoints).Distinct(StringComparer.Ordinal))
        {
            facts.Add($"(=> (<= {exact} {point}) (<= {rounded} {point}))");
            facts.Add($"(=> (>= {exact} {point}) (>= {rounded} {point}))");
        }
        // Integers are decimals (at scale 0, below 2^96), so the result never crosses one either: it lies between the
        // floor and the ceiling of the exact result (which makes an integer result exact). Beyond 2^96 the operation
        // throws, so what is said of the result there does not matter.
        if (integerBounds)
        {
            facts.Add($"(<= (to_real (to_int {exact})) {rounded})");
            facts.Add($"(<= {rounded} (- (to_real (to_int (- {exact})))))");
        }
        else
        {
            // Without them: the error is at most half a unit of the last kept digit, a unit being at most 1 (a
            // rounding that leaves values beyond decimal's range alone satisfies this too).
            facts.Add($"(<= (- {exact} 0.5) {rounded})");
            facts.Add($"(<= {rounded} (+ {exact} 0.5))");
        }
        return $"(and {string.Join(" ", facts)})";
    }

    /// <summary>The ground decimal values compared so far (see <see cref="RecordDecimalPoint"/>).</summary>
    private readonly List<string> _decimalPoints = new();

    /// <summary>A ground rounded result, and for a sum or difference its two addends (<c>a</c> and <c>b</c>, or <c>a</c> and <c>-b</c>).</summary>
    private sealed record PointRounding(string Exact, string Rounded, string[] Addends);

    /// <summary>The ground rounded results made so far, which every compared decimal is related to.</summary>
    private readonly List<PointRounding> _pointRoundings = new();

    /// <summary>
    /// An operand of a decimal comparison (<c>&lt; &lt;= &gt; &gt;=</c>) is the value of a C# decimal expression, so it
    /// is a decimal, and no rounding to the decimal grid crosses it: each rounded result made before or after is
    /// stated to stay on its side. This is what lets a loop invariant such as <c>total &lt;= 1000m * i</c> survive
    /// <c>total += x</c> with <c>x &lt;= 1000m</c>, which the floor and ceiling of the exact result (to_int) also give,
    /// but far more slowly. A value whose computation throws is not a decimal, but on that path the comparison is
    /// never made, and a rounding that leaves values beyond decimal's range alone still satisfies the fact.
    /// </summary>
    private void RecordDecimalPoint(string term, Location loc)
    {
        if (_inQuantifierDepth > 0 || _assertionBinders.Count > 0 || term == "0.0" || BoundNameToken.IsMatch(term) ||
            _decimalPoints.Contains(term))
        {
            return;
        }

        _decimalPoints.Add(term);
        foreach (var rounding in _pointRoundings)
        {
            AssumeModelled($"(and {string.Join(" ", DecimalPointFacts(rounding, term))})", PremiseKind.DecimalRounding,
                "how .NET rounds a decimal result, against a value it is compared with", loc);
        }
    }

    /// <summary>
    /// The rounded result stays on its side of <paramref name="point"/>, and, for a sum <c>x + c</c> whose addend
    /// <c>c</c> and the point <c>K</c> both have a known shape, of <c>K + c</c> too when that is certainly a decimal
    /// (from <c>x &lt;= K</c>, <c>x + c &lt;= K + c</c>: from <c>amount &lt;= 1000m</c>, <c>amount + 1m &lt;= 1001m</c>).
    /// </summary>
    private IEnumerable<string> DecimalPointFacts(PointRounding rounding, string point)
    {
        yield return DecimalPointFact(rounding.Exact, rounding.Rounded, point);
        if (rounding.Addends.Length == 0 || !TryGetDecimalShape(point, out var ps, out var pb)) yield break;
        foreach (var addend in rounding.Addends)
        {
            if (TryGetDecimalShape(addend, out var cs, out var cb) &&
                (pb + cb) * BigInteger.Pow(10, Math.Max(ps, cs)) < (BigInteger.One << 96))
            {
                // K + c is a decimal only within the bounds the shapes give (see DecimalBoxes).
                yield return $"(=> {DecimalBoxes((point, -pb, pb), (addend, -cb, cb))} " +
                             $"{DecimalPointFact(rounding.Exact, rounding.Rounded, $"(+ {point} {addend})")})";
            }
        }
    }

    private static string DecimalPointFact(string exact, string rounded, string point) =>
        $"(and (=> (<= {exact} {point}) (<= {rounded} {point})) (=> (>= {exact} {point}) (>= {rounded} {point})))";

    // ---- conversions -----------------------------------------------------------------------------------------------

    /// <summary>
    /// <c>(decimal)d</c> and <c>(double)m</c> (and the float forms). To decimal throws <c>OverflowException</c> for NaN,
    /// an infinity, or a value beyond decimal.MaxValue in size. Its value differs between runtimes: .NET 8-10 round to
    /// 15 significant digits (7 for float), .NET 11 converts almost exactly. So only facts true of both are stated: the
    /// sign, zero for zero, and a distance from the exact value that covers the 15-digit rounding (see
    /// docs/trusted-core.md). To double is not always correctly rounded either, so the same holds there.
    /// </summary>
    private bool TryLowerFloatDecimalConversion(SmtTypedTerm inner, ITypeSymbol target, string syntax, string gamma, Location loc,
        bool emitObligations, out SmtTypedTerm converted)
    {
        converted = default!;
        inner = _translator.UnwrapRefinedIfApplicable(inner);
        var srcSort = _types.GetSort(inner.Type);
        var dstSort = _types.GetSort(target);
        if (SmtFloat.IsFloatSort(srcSort) && target.SpecialType == SpecialType.System_Decimal)
        {
            var x = inner.Term;
            if (srcSort == SmtFloat.Half)
            {
                // (decimal)h is (decimal)(float)h on .NET 8 to 11 (#194), and Half to float is exact.
                x = $"({SmtFloat.ToFp(SmtFloat.Single)} {SmtFloat.Rne} {x})";
                srcSort = SmtFloat.Single;
            }
            var limit = SmtFloat.ExactIntegerLiteral(BigInteger.One << 96, srcSort)!;
            if (ChecksThrowingOperations(emitObligations))
            {
                // The largest double below 2^96 is below decimal.MaxValue; 2^96 itself is above it. NaN fails both.
                EmitSafetyObligation("Overflow",
                    $"Conversion of '{inner.Type.Name}' to 'Decimal' must stay within decimal.MinValue..MaxValue (OverflowException; NaN and the infinities throw too) in '{syntax}'",
                    loc, gamma, $"(and (fp.lt {x} {limit}) (fp.gt {x} (fp.neg {limit})))");
            }

            var digits = srcSort == SmtFloat.Single ? "(/ 1.0 1000000.0)" : "(/ 1.0 100000000000000.0)";
            var function = srcSort == SmtFloat.Single ? "ver-f32-to-dec" : "ver-f64-to-dec";
            DeclareOnce($"(declare-fun {function} ({srcSort}) Real)");
            var result = $"({function} {x})";
            if (_inQuantifierDepth == 0 && _statedFacts.Add(result))
            {
                var exact = SmtFloat.ToReal(x);
                var size = $"(ite (>= {exact} 0.0) {exact} (- {exact}))";
                var error = $"(+ {DecimalHalfUlp28} (* {digits} {size}))";
                var finite = $"(and (fp.lt {x} {limit}) (fp.gt {x} (fp.neg {limit})))";
                AssumeModelled(
                    $"(=> {finite} (and (<= (- {exact} {error}) {result}) (<= {result} (+ {exact} {error})) " +
                    $"(=> (fp.isPositive {x}) (>= {result} 0.0)) (=> (fp.isNegative {x}) (<= {result} 0.0)) (=> (fp.isZero {x}) (= {result} 0.0))))",
                    PremiseKind.DecimalRounding, "how .NET converts a double or float to decimal", loc);
            }
            converted = new SmtTypedTerm(result, target);
            return true;
        }

        if (inner.Type.SpecialType == SpecialType.System_Decimal && dstSort == SmtFloat.Half)
        {
            converted = DecimalToHalf(inner.Term, target, loc);
            return true;
        }

        if (inner.Type.SpecialType == SpecialType.System_Decimal && SmtFloat.IsFloatSort(dstSort))
        {
            var m = inner.Term;
            var function = dstSort == SmtFloat.Single ? "ver-dec-to-f32" : "ver-dec-to-f64";
            DeclareOnce($"(declare-fun {function} (Real) {dstSort})");
            var result = $"({function} {m})";
            if (_inQuantifierDepth == 0 && _statedFacts.Add(result))
            {
                // A few units in the last place of double (float adds its own rounding); never NaN or infinite.
                var relative = dstSort == SmtFloat.Single ? "(/ 1.0 4194304.0)" : "(/ 1.0 1125899906842624.0)";
                var size = $"(ite (>= {m} 0.0) {m} (- {m}))";
                var real = SmtFloat.ToReal(result);
                AssumeModelled(
                    $"(and (not (fp.isNaN {result})) (not (fp.isInfinite {result})) " +
                    $"(<= (- {m} (* {relative} {size})) {real}) (<= {real} (+ {m} (* {relative} {size}))) " +
                    $"(=> (> {m} 0.0) (fp.isPositive {result})) (=> (< {m} 0.0) (fp.isNegative {result})) (=> (= {m} 0.0) (fp.isZero {result})))",
                    PremiseKind.DecimalRounding, "how .NET converts a decimal to double or float", loc);
            }
            converted = new SmtTypedTerm(result, target);
            return true;
        }

        return false;
    }

    /// <summary>
    /// An integer converted to double or float, rounded to nearest. An Int-sorted value goes through the bit-vector of its
    /// type (see <c>ToBitVec</c>): Z3 decides the conversion from bits far more easily than from an Int.
    /// </summary>
    private bool TryLowerIntegralToFloat(SmtTypedTerm inner, ITypeSymbol target, out SmtTypedTerm converted)
    {
        converted = default!;
        var dstSort = _types.GetSort(target);
        if (!SmtFloat.IsFloatSort(dstSort) || _types.GetSort(inner.Type) != "Int" ||
            !TryGetIntegralBounds(inner.Type, out var min, out var max, out var bits, out var signed))
            return false;

        var width = Math.Max(bits, 32);
        var bv = ToBitVec(inner.Term, width, min, max);
        var toFp = signed ? SmtFloat.ToFp(dstSort) : SmtFloat.ToFp(dstSort).Replace("to_fp", "to_fp_unsigned");
        converted = new SmtTypedTerm($"({toFp} {SmtFloat.Rne} {bv})", target);
        if (bits <= dstSort switch { SmtFloat.Single => 16, SmtFloat.Half => 8, _ => 32 })
        {
            // Exact: the significand holds every value of the type, so converting back gives the integer itself.
            _exactFloatOfInteger[converted.Term] = inner;
        }
        return true;
    }

    /// <summary>Floating-point terms that are an integer converted exactly, with that integer.</summary>
    private readonly Dictionary<string, SmtTypedTerm> _exactFloatOfInteger = new(StringComparer.Ordinal);

    private void PropagateExactFloatOfInteger(string term, string name)
    {
        if (_exactFloatOfInteger.TryGetValue(term, out var integer))
            _exactFloatOfInteger[name] = integer;
    }

    /// <summary>
    /// A double or float converted to an integer type: truncated toward zero. NaN, the infinities and values whose
    /// truncation is outside the target's range throw <c>OverflowException</c> in a checked context; unchecked, the
    /// result is unspecified (it differs between .NET versions and platforms), so it is any value of the type.
    /// </summary>
    private SmtTypedTerm LowerFloatToIntegral(SmtTypedTerm inner, ITypeSymbol target, BigInteger min, BigInteger max, int bits, bool signed,
        bool isChecked, string gamma, Location loc)
    {
        var sort = _types.GetSort(inner.Type);
        var x = inner.Term;
        if (_exactFloatOfInteger.TryGetValue(x, out var integer))
        {
            // (int)(double)n: the integer n itself, converted as an integer (Z3 decides that far more easily).
            if (TryLowerIntegralOrEnumConversion(integer, target, isChecked, gamma, loc, out var direct))
                return direct;
            return _translator.ConvertTo(integer, target);
        }
        // trunc(x) is within [min, max] exactly when min - 1 < x < max + 1 (false for NaN).
        var lower = SmtFloat.ExactIntegerLiteral(min - 1, sort) is { } belowMin
            ? $"(fp.gt {x} {belowMin})"
            : SmtFloat.ExactIntegerLiteral(min, sort) is { } minLit
                ? $"(fp.geq {x} {minLit})"
                : $"(and (not (fp.isNaN {x})) (not (fp.isInfinite {x})) (< {CalendarArithmetic.FormatBigInt(min - 1)} {SmtFloat.ToReal(x)}))";
        var upper = SmtFloat.ExactIntegerLiteral(max + 1, sort) is { } aboveMax
            ? $"(fp.lt {x} {aboveMax})"
            : $"(and (not (fp.isNaN {x})) (not (fp.isInfinite {x})) (< {SmtFloat.ToReal(x)} {CalendarArithmetic.FormatBigInt(max + 1)}))";
        var inRange = $"(and {lower} {upper})";

        var dstSort = _types.GetSort(target);
        string truncated;
        if (sort == SmtFloat.Half && bits > 17)
        {
            // A finite Half is at most 65504 in size, so its truncation, where it is in range, fits 17 signed bits: a narrow
            // vector, extended, which Z3 decides far faster than one of the target's width (#194).
            var small = $"((_ fp.to_sbv 17) RTZ {x})";
            truncated = ContractExpressionTranslator.IsBitVecSort(dstSort)
                ? $"((_ sign_extend {(dstSort == "(_ BitVec 32)" ? 15 : 47)}) {small})"
                : FromBitVec(small, 17, signed: true);
        }
        else if (ContractExpressionTranslator.IsBitVecSort(dstSort))
        {
            var width = dstSort == "(_ BitVec 32)" ? 32 : 64;
            truncated = $"((_ fp.to_sbv {width}) RTZ {x})";
        }
        else
        {
            truncated = FromBitVec($"((_ fp.to_{(signed ? "sbv" : "ubv")} {bits}) RTZ {x})", bits, signed);
        }

        if (isChecked)
        {
            EmitSafetyObligation("Overflow",
                $"Conversion of '{inner.Type.Name}' to '{target.Name}' must stay within target range (NaN and the infinities throw too)",
                loc, gamma, inRange);
            return new SmtTypedTerm(truncated, target);
        }

        if (_inQuantifierDepth > 0)
        {
            throw new ContractLoweringException(
                $"Unchecked conversion of '{inner.Type.Name}' to '{target.Name}' inside a quantifier is not supported; use checked(...) or bound the value.");
        }

        var undef = FreshValue("realCastUndef", new SmtTypedTerm(_types.GetDefaultTerm(target), target), Origin.Primitive);
        AssumeIntegralRange(undef, loc);
        return new SmtTypedTerm($"(ite {inRange} {truncated} {undef.Term})", target);
    }

    // ---- Math, MathF, double and float members ----------------------------------------------------------------------

    private bool TryLowerFloatIntrinsic(
        IInvocationOperation inv,
        SmtTypedTerm? recvTerm,
        IReadOnlyList<SmtTypedTerm> argValues,
        string gamma,
        Location loc,
        bool emitObligations,
        out SmtTypedTerm result)
    {
        result = default!;
        var method = inv.TargetMethod;
        var containing = method.ContainingType;
        if (containing is null)
            return false;

        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);
        var intType = _compilation.GetSpecialType(SpecialType.System_Int32);

        if (!method.IsStatic && recvTerm is not null && SmtFloat.IsFloatingPointType(containing))
        {
            var recv = _translator.UnwrapRefinedIfApplicable(recvTerm);
            if (method.Name is "Equals" or "CompareTo" && argValues.Count == 1 &&
                !SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, containing))
            {
                throw new ContractLoweringException(
                    $"'{inv.Syntax}' compares a {containing.Name} with an object, which is not modeled; compare two {containing.Name} values.");
            }
            if (method.Name == "Equals" && argValues.Count == 1)
            {
                // Unlike ==, Equals says NaN equals NaN (and still -0.0 equals 0.0).
                var (l, r, _) = _translator.UnifyNumericPair(recv, argValues[0]);
                result = new SmtTypedTerm(SmtFloat.EqualsTerm(l, r), boolType);
                return true;
            }
            if (method.Name == "CompareTo" && argValues.Count == 1)
            {
                // NaN is below every other value and equal to itself; -0.0 and 0.0 compare equal.
                var (l, r, _) = _translator.UnifyNumericPair(recv, argValues[0]);
                var minusOne = IntegerLiteralOfType(intType, BigInteger.MinusOne);
                var one = IntegerLiteralOfType(intType, BigInteger.One);
                var zero = IntegerLiteralOfType(intType, BigInteger.Zero);
                result = new SmtTypedTerm(
                    $"(ite (fp.lt {l} {r}) {minusOne} (ite (fp.gt {l} {r}) {one} (ite (fp.eq {l} {r}) {zero} " +
                    $"(ite (fp.isNaN {l}) (ite (fp.isNaN {r}) {zero} {minusOne}) {one}))))", intType);
                return true;
            }
            return false;
        }

        // The static members of Half (IsNaN, Abs, Round, ...) are not modelled (#194): only its operators, conversions,
        // Equals and CompareTo are.
        var typeName = Verifiable.Shared.CheckedCodeRules.FrameworkName(containing);
        if (!method.IsStatic || SmtFloat.IsHalfType(containing) || !(typeName is "System.Math" or "System.MathF" || SmtFloat.IsFloatingPointType(containing)))
            return false;
        if (argValues.Count == 0 || method.Parameters.Length != argValues.Count || !SmtFloat.IsFloatingPointType(method.Parameters[0].Type))
            return false;

        var args = argValues.Select(a => _translator.UnwrapRefinedIfApplicable(a)).ToList();
        var sort = _types.GetSort(method.Parameters[0].Type);
        var allFloat = method.Parameters.All(p => SymbolEqualityComparer.Default.Equals(p.Type, method.Parameters[0].Type));
        var x = _translator.ConvertTo(args[0], method.Parameters[0].Type).Term;
        var rne = SmtFloat.Rne;
        var returnType = method.ReturnType;

        string? Unary(string op) => args.Count == 1 ? $"({op} {x})" : null;
        string? term = null;
        switch (method.Name)
        {
            case "IsNaN": term = Unary("fp.isNaN"); break;
            case "IsInfinity": term = Unary("fp.isInfinite"); break;
            case "IsPositiveInfinity": term = args.Count == 1 ? $"(and (fp.isInfinite {x}) (fp.isPositive {x}))" : null; break;
            case "IsNegativeInfinity": term = args.Count == 1 ? $"(and (fp.isInfinite {x}) (fp.isNegative {x}))" : null; break;
            case "IsFinite": term = args.Count == 1 ? $"(not (or (fp.isNaN {x}) (fp.isInfinite {x})))" : null; break;
            case "IsNormal": term = Unary("fp.isNormal"); break;
            case "IsSubnormal": term = Unary("fp.isSubnormal"); break;
            case "IsNegative" when args.Count == 1:
            {
                // The sign bit. NaN has one too (double.NaN's is set), which the model does not hold: any bool there.
                var nanSign = FreshValue("nanSign", new SmtTypedTerm("false", boolType), Origin.Primitive);
                term = $"(ite (fp.isNaN {x}) {nanSign.Term} (fp.isNegative {x}))";
                break;
            }
            case "Abs": term = Unary("fp.abs"); break;
            case "Sqrt" when args.Count == 1:
                term = LowerFloatSqrt(inv, x, sort, returnType);
                break;
            case "Floor": term = args.Count == 1 ? $"(fp.roundToIntegral RTN {x})" : null; break;
            case "Ceiling": term = args.Count == 1 ? $"(fp.roundToIntegral RTP {x})" : null; break;
            case "Truncate": term = args.Count == 1 ? $"(fp.roundToIntegral RTZ {x})" : null; break;
            case "Round" when args.Count == 1:
                term = $"(fp.roundToIntegral RNE {x})";
                break;
            case "Round" when args.Count == 2 && method.Parameters[1].Type.Name == "MidpointRounding" &&
                             inv.Arguments.FirstOrDefault(a => SymbolEqualityComparer.Default.Equals(a.Parameter, method.Parameters[1]))?.Value.ConstantValue is { HasValue: true, Value: int mode }:
                var rounding = mode switch { 0 => "RNE", 1 => "RNA", 2 => "RTZ", 3 => "RTN", 4 => "RTP", _ => null };
                term = rounding is null ? null : $"(fp.roundToIntegral {rounding} {x})";
                break;
            case "Max" when args.Count == 2 && allFloat:
            case "Min" when args.Count == 2 && allFloat:
            {
                var y = _translator.ConvertTo(args[1], method.Parameters[1].Type).Term;
                term = method.Name == "Max" ? SmtFloat.Max(x, y) : SmtFloat.Min(x, y);
                break;
            }
            case "Clamp" when args.Count == 3 && allFloat:
            {
                var lo = _translator.ConvertTo(args[1], method.Parameters[1].Type).Term;
                var hi = _translator.ConvertTo(args[2], method.Parameters[2].Type).Term;
                if (ChecksThrowingOperations(emitObligations))
                {
                    // Math.Clamp throws ArgumentException when min > max (a NaN bound does not throw).
                    EmitSafetyObligation("Precondition", "Math.Clamp requires min <= max", loc, gamma, $"(not (fp.gt {lo} {hi}))");
                }
                term = LowerFloatClamp(inv, x, lo, hi, sort, returnType);
                break;
            }
            case "Sign" when args.Count == 1:
            {
                // A value converted from an integer or a decimal (or a constant other than NaN) is never NaN. Asking Z3
                // would make it expand the whole integer-to-float conversion, which timed out on a loaded CI runner.
                if (ChecksThrowingOperations(emitObligations) && !IsNeverNaN(inv.Arguments[0].Value))
                {
                    EmitSafetyObligation("Precondition",
                        $"Math.Sign throws ArithmeticException when its argument is NaN, and '{inv.Arguments[0].Value.Syntax}' may be NaN",
                        loc, gamma, $"(not (fp.isNaN {x}))");
                }
                var minusOne = IntegerLiteralOfType(intType, BigInteger.MinusOne);
                var one = IntegerLiteralOfType(intType, BigInteger.One);
                var zero = IntegerLiteralOfType(intType, BigInteger.Zero);
                term = $"(ite (fp.lt {x} {SmtFloat.PositiveZero(sort)}) {minusOne} (ite (fp.gt {x} {SmtFloat.PositiveZero(sort)}) {one} {zero}))";
                break;
            }
            case "FusedMultiplyAdd" when args.Count == 3 && allFloat:
            {
                var y = _translator.ConvertTo(args[1], method.Parameters[1].Type).Term;
                var z = _translator.ConvertTo(args[2], method.Parameters[2].Type).Term;
                term = $"(fp.fma {rne} {x} {y} {z})";
                break;
            }
        }

        term ??= TryLowerFloatMathMember(inv, method.Name, args, x, sort, returnType);
        if (term is null)
            return false;
        result = new SmtTypedTerm(term, returnType);
        return true;
    }

    /// <summary>
    /// True when <paramref name="operation"/> certainly is not NaN by its shape alone: a constant that is not NaN, or a
    /// conversion (implicit or explicit) to <c>double</c>/<c>float</c> from an integer type, <c>char</c>, <c>decimal</c>, or
    /// from another such value. Every such conversion gives a finite or infinite number, never NaN.
    /// </summary>
    private static bool IsNeverNaN(IOperation operation)
    {
        while (true)
        {
            if (operation is IParenthesizedOperation paren)
            {
                operation = paren.Operand;
                continue;
            }

            if (operation.ConstantValue is { HasValue: true, Value: var value })
                return value switch { double d => !double.IsNaN(d), float f => !float.IsNaN(f), null => false, _ => true };

            if (operation is IConversionOperation { Operand: var operand, Type.IsReferenceType: false })
            {
                switch (operand.Type?.SpecialType)
                {
                    case SpecialType.System_SByte:
                    case SpecialType.System_Byte:
                    case SpecialType.System_Int16:
                    case SpecialType.System_UInt16:
                    case SpecialType.System_Int32:
                    case SpecialType.System_UInt32:
                    case SpecialType.System_Int64:
                    case SpecialType.System_UInt64:
                    case SpecialType.System_Char:
                    case SpecialType.System_Decimal:
                        return true;
                    case SpecialType.System_Double:
                    case SpecialType.System_Single:
                        operation = operand;
                        continue;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// <c>Math.Clamp</c> is exact on every runtime: a NaN bound is skipped, and -0.0 equals +0.0. <c>double.Clamp</c> and
    /// <c>float.Clamp</c> are <c>Math.Clamp</c> on .NET 8 and 9, but on .NET 10 and later they are <c>Min(Max(x, lo), hi)</c>
    /// with IEEE 754:2019 minimum and maximum: a NaN anywhere gives NaN, and -0.0 is below +0.0 (#381). The runtime is not
    /// known to the proof, so their result is one of the two.
    /// </summary>
    private string LowerFloatClamp(IInvocationOperation inv, string x, string lo, string hi, string sort, ITypeSymbol returnType)
    {
        var mathClamp = $"(ite (fp.lt {x} {lo}) {lo} (ite (fp.gt {x} {hi}) {hi} {x}))";
        var method = inv.TargetMethod;
        if (!SymbolEqualityComparer.Default.Equals(method.ContainingType, method.Parameters[0].Type))
            return mathClamp;
        if (_inQuantifierDepth > 0 || _specSumDepth > 0 || _inSpecQuantifierDepth > 0 || _assertionBinders.Count > 0 ||
            BoundNameToken.IsMatch(x) || BoundNameToken.IsMatch(lo) || BoundNameToken.IsMatch(hi))
        {
            throw new ContractLoweringException(
                $"'{inv.Syntax}' returns a different result on .NET 8/9 and .NET 10 and later when a bound is NaN or a zero, so it is not modelled inside Spec.ForAll, Spec.Exists, Spec.Sum or a LINQ lambda; compute it in a local first, or use Math.Clamp.");
        }
        var propagating = SmtFloat.Min(SmtFloat.Max(x, lo), hi);
        var clamped = FreshValue("genericClamp", new SmtTypedTerm(SmtFloat.PositiveZero(sort), returnType), Origin.Primitive).Term;
        var floatSort = FloatSortOf(sort);
        var clampedTerm = SmtTerm.Terms.Var(clamped, floatSort);
        var oneOfTwo = SmtTerm.Terms.Or(
            SmtTerm.Terms.Eq(clampedTerm, SmtTerm.Raw(mathClamp, floatSort)),
            SmtTerm.Terms.Eq(clampedTerm, SmtTerm.Raw(propagating, floatSort)));
        AssumeModelled(oneOfTwo.ToString(), PremiseKind.GenericClampFact, clamped, Location.None);
        return clamped;
    }

    private static SmtSort FloatSortOf(string sort)
    {
        if (string.Equals(sort, SmtFloat.Single, StringComparison.Ordinal))
            return SmtSort.Float(8, 24);
        return string.Equals(sort, SmtFloat.Half, StringComparison.Ordinal) ? SmtSort.Float(5, 11) : SmtSort.Float(11, 53);
    }

    /// <summary>
    /// <c>Math.Sqrt</c> / <c>MathF.Sqrt</c>. Z3 turns <c>fp.sqrt</c> into a large bit-level circuit, which made a simple
    /// claim such as <c>Math.Sqrt(x) >= 0</c> time out (VER103). A constant argument gets the exact result (.NET's square
    /// root is correctly rounded, so <c>Math.Sqrt</c> here gives the same bits as at run time). Otherwise the result is a
    /// fresh value with only facts that IEEE 754 guarantees for a correctly rounded square root:
    /// NaN or a negative argument gives NaN; ±0 gives the same zero; +∞ gives +∞; a positive finite argument gives a
    /// positive finite result, at most the argument when it is at least 1 and at least the argument when it is at most 1.
    /// This is sound but weaker than <c>fp.sqrt</c>: claims about exact digits of a computed square root are not proved.
    /// Inside a quantifier body, where no fresh symbol can be bound, the exact <c>fp.sqrt</c> term is used.
    /// </summary>
    private string LowerFloatSqrt(IInvocationOperation inv, string x, string sort, ITypeSymbol returnType)
    {
        var argument = inv.Arguments[0].Value;
        if (argument.ConstantValue is { HasValue: true, Value: double d } && sort != SmtFloat.Single)
            return SmtFloat.Literal(Math.Sqrt(d));
        if (argument.ConstantValue is { HasValue: true, Value: float f } && sort == SmtFloat.Single)
            return SmtFloat.Literal((float)Math.Sqrt(f)); // double rounding is exact for a float square root
        if (_inQuantifierDepth > 0)
            return $"(fp.sqrt {SmtFloat.Rne} {x})";

        var r = FreshValue("sqrt", new SmtTypedTerm(SmtFloat.PositiveZero(sort), returnType), Origin.Primitive).Term;
        var zero = SmtFloat.PositiveZero(sort);
        var one = SmtFloat.Literal(1.0, sort);
        AssumeModelled($"(=> (or (fp.isNaN {x}) (fp.lt {x} {zero})) (fp.isNaN {r}))", PremiseKind.SqrtFact, r, Location.None);
        AssumeModelled($"(=> (fp.isZero {x}) (= {r} {x}))", PremiseKind.SqrtFact, r, Location.None);
        AssumeModelled($"(=> (and (fp.isInfinite {x}) (fp.isPositive {x})) (= {r} {x}))", PremiseKind.SqrtFact, r, Location.None);
        AssumeModelled($"(=> (and (fp.gt {x} {zero}) (not (fp.isInfinite {x}))) " +
                     $"(and (fp.gt {r} {zero}) (not (fp.isInfinite {r})) (not (fp.isNaN {r}))))", PremiseKind.SqrtFact, r, Location.None);
        AssumeModelled($"(=> (and (fp.geq {x} {one}) (not (fp.isInfinite {x}))) (fp.leq {r} {x}))", PremiseKind.SqrtFact, r, Location.None);
        AssumeModelled($"(=> (and (fp.gt {x} {zero}) (fp.leq {x} {one})) (fp.geq {r} {x}))", PremiseKind.SqrtFact, r, Location.None);
        return r;
    }

    /// <summary>
    /// A constant pattern on a double or float: C# matches NaN by <c>double.IsNaN</c> and any other constant by
    /// <c>==</c> (so <c>-0.0 is 0.0</c>). Null when the subject is not floating point.
    /// </summary>
    private string? FloatConstantPattern(SmtTypedTerm subject, SmtTypedTerm constant, IOperation constantOp)
    {
        var subjectTerm = subject.Term;
        string? none = null;
        ITypeSymbol subjectType = subject.Type;
        if (_types.TryGetNullableInfo(subject.Type, out _, out var optId, out var payload))
        {
            if (constantOp.ConstantValue is { HasValue: true, Value: null })
                return null;
            subjectTerm = $"(opt-val-{optId} {subject.Term})";
            subjectType = payload!;
            none = $"opt-none-{optId}";
        }

        var sort = _types.GetSort(subjectType);
        if (!SmtFloat.IsFloatSort(sort))
            return null;

        var c = _translator.UnwrapRefinedIfApplicable(constant);
        if (_types.TryGetNullableInfo(c.Type, out _, out var cOpt, out var cInner))
        {
            c = new SmtTypedTerm($"(opt-val-{cOpt} {c.Term})", cInner!);
        }
        var value = _translator.ConvertTo(c, subjectType).Term;
        var isNaN = constantOp.ConstantValue is { HasValue: true, Value: double d } && double.IsNaN(d) ||
                    constantOp.ConstantValue is { HasValue: true, Value: float f } && float.IsNaN(f);
        var test = isNaN ? $"(fp.isNaN {subjectTerm})" : $"(fp.eq {subjectTerm} {value})";
        return none is null ? test : $"(and (not (= {subject.Term} {none})) {test})";
    }
}
