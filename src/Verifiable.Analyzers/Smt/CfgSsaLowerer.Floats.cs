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
            AddAssertion(
                $"(ite {nan} (fp.isNaN {rem}) (ite (fp.isInfinite {r}) (= {rem} {l}) {finite}))",
                "FloatRemainder", $"fmod of {l} and {r}", Location.None);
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
                return sum;
            }
            // a - b never crosses a or -b; a + b never crosses a or b.
            var addend = kind == BinaryOperatorKind.Add ? r : $"(- {r})";
            PropagateDecimalShape(r, addend);
            return DecimalRounded("ver-dec-add", sum, new[] { l, addend }, loc);
        }

        var exact = kind == BinaryOperatorKind.Multiply ? $"(* {l} {r})" : $"(/ {l} {r})";
        if (kind == BinaryOperatorKind.Multiply &&
            TryGetDecimalShape(l, out var ls, out var lb) && TryGetDecimalShape(r, out var rs, out var rb) &&
            ls + rs <= 28 && lb * rb * BigInteger.Pow(10, ls + rs) < limit)
        {
            // The product has at most ls + rs decimal places, and at that scale its digits fit 96 bits: it is exact.
            RecordDecimalShape(exact, ls + rs, lb * rb);
            return exact;
        }
        return DecimalRounded(kind == BinaryOperatorKind.Multiply ? "ver-dec-mul" : "ver-dec-div", exact, new[] { l, r }, loc);
    }

    /// <summary>
    /// What is known of a decimal term without the solver: a multiple of <c>10^-Scale</c>, and at most <c>Bound</c> in
    /// size. Known for literals, converted integers, the exact + - * of those, rounding them, exact decimal sums, and
    /// values a precondition fixes (see <see cref="RecordDecimalShapesFromPremise"/>).
    /// </summary>
    private readonly Dictionary<string, (int Scale, BigInteger Bound)> _decimalShapes = new(StringComparer.Ordinal);

    private bool TryGetDecimalShape(string term, out int scale, out BigInteger bound)
    {
        if (_decimalShapes.TryGetValue(term, out var shape))
        {
            (scale, bound) = shape;
            return true;
        }
        // A constant written as the translation writes decimals (the 1 of x++, for example): 12.0, (/ 1234 100), (- ...).
        return TryParseDecimalConstantShape(term, out scale, out bound);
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
    /// Shapes that a precondition gives (#163): an unguarded <c>Spec.Requires</c> holds on every path of the method, so
    /// when its top-level conjuncts say that <c>x</c> has <c>d</c> decimal places (<c>decimal.Round(x, d) == x</c>, in
    /// either order, also through an inlined helper) and bound it on both sides by constants, <c>x</c> is a multiple of
    /// <c>10^-d</c> no larger than the bounds, everywhere in the method. That is the usual way to say that an amount is
    /// money, and it keeps sums of such amounts exact.
    /// </summary>
    private void RecordDecimalShapesFromPremise(string formula)
    {
        var conjuncts = new List<string>();
        FlattenConjunction(formula, conjuncts);
        var grids = new Dictionary<string, int>(StringComparer.Ordinal);
        var lower = new Dictionary<string, BigInteger>(StringComparer.Ordinal);
        var upper = new Dictionary<string, BigInteger>(StringComparer.Ordinal);
        foreach (var conjunct in conjuncts)
        {
            var parts = SplitSmtApplication(conjunct);
            if (parts is not { Count: 3 }) continue;
            var (op, left, right) = (parts[0], parts[1], parts[2]);
            if (op == "=")
            {
                if (_roundingGrids.TryGetValue(left, out var lg) && lg.Argument == right) grids[right] = lg.Digits;
                else if (_roundingGrids.TryGetValue(right, out var rg) && rg.Argument == left) grids[left] = rg.Digits;
                continue;
            }

            // x <= c and c >= x bound x from above; x >= c and c <= x from below. The size bound is |c| rounded up.
            bool? xIsLeft = TryParseDecimalNumeral(right, out var c) ? true : TryParseDecimalNumeral(left, out c) ? false : null;
            if (xIsLeft is null || op is not ("<=" or "<" or ">=" or ">")) continue;
            var x = xIsLeft.Value ? left : right;
            if (BoundNameToken.IsMatch(x)) continue;
            var upperBound = (op is "<=" or "<") == xIsLeft.Value;
            (upperBound ? upper : lower)[x] = c;
        }

        foreach (var pair in grids)
        {
            if (lower.TryGetValue(pair.Key, out var lo) && upper.TryGetValue(pair.Key, out var hi) && !BoundNameToken.IsMatch(pair.Key))
            {
                RecordDecimalShape(pair.Key, pair.Value, BigInteger.Max(lo, hi));
            }
        }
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

    /// <summary>Records that <paramref name="derived"/> holds the same decimal as <paramref name="source"/> (an SSA name bound to it, a negation).</summary>
    private void PropagateDecimalShape(string source, string derived)
    {
        if (TryGetDecimalShape(source, out var scale, out var bound))
            _decimalShapes[derived] = (scale, bound);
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
        AddAssertion($"(and {string.Join(" ", facts)})", "DecimalRounding", $"decimal rounding of {exact}", loc);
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
            AddAssertion(link, "DecimalRounding", "a rounded result is its rounding function's value", Location.None);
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
            AddAssertion($"(and {string.Join(" ", DecimalPointFacts(rounding, term))})", "DecimalRounding",
                $"decimal rounding of {rounding.Exact} against {term}", loc);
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
                yield return DecimalPointFact(rounding.Exact, rounding.Rounded, $"(+ {point} {addend})");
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
                AddAssertion(
                    $"(=> {finite} (and (<= (- {exact} {error}) {result}) (<= {result} (+ {exact} {error})) " +
                    $"(=> (fp.isPositive {x}) (>= {result} 0.0)) (=> (fp.isNegative {x}) (<= {result} 0.0)) (=> (fp.isZero {x}) (= {result} 0.0))))",
                    "DecimalRounding", $"(decimal) of {x}", loc);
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
                AddAssertion(
                    $"(and (not (fp.isNaN {result})) (not (fp.isInfinite {result})) " +
                    $"(<= (- {m} (* {relative} {size})) {real}) (<= {real} (+ {m} (* {relative} {size}))) " +
                    $"(=> (> {m} 0.0) (fp.isPositive {result})) (=> (< {m} 0.0) (fp.isNegative {result})) (=> (= {m} 0.0) (fp.isZero {result})))",
                    "DecimalRounding", $"({dstSort}) of {m}", loc);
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

        var undef = BindSsaValue("realCastUndef", new SmtTypedTerm(_types.GetDefaultTerm(target), target), isFreshFreeSymbol: true);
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
        var typeName = containing.ToDisplayString();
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
                var nanSign = BindSsaValue("nanSign", new SmtTypedTerm("false", boolType), isFreshFreeSymbol: true);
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
                term = $"(ite (fp.lt {x} {lo}) {lo} (ite (fp.gt {x} {hi}) {hi} {x}))";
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
                    case SpecialType.System_SByte: case SpecialType.System_Byte: case SpecialType.System_Int16:
                    case SpecialType.System_UInt16: case SpecialType.System_Int32: case SpecialType.System_UInt32:
                    case SpecialType.System_Int64: case SpecialType.System_UInt64: case SpecialType.System_Char:
                    case SpecialType.System_Decimal:
                        return true;
                    case SpecialType.System_Double: case SpecialType.System_Single:
                        operation = operand;
                        continue;
                }
            }

            return false;
        }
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

        var r = BindSsaValue("sqrt", new SmtTypedTerm(SmtFloat.PositiveZero(sort), returnType), isFreshFreeSymbol: true).Term;
        var zero = SmtFloat.PositiveZero(sort);
        var one = SmtFloat.Literal(1.0, sort);
        AddAssertion($"(=> (or (fp.isNaN {x}) (fp.lt {x} {zero})) (fp.isNaN {r}))", "SqrtFact", r, Location.None);
        AddAssertion($"(=> (fp.isZero {x}) (= {r} {x}))", "SqrtFact", r, Location.None);
        AddAssertion($"(=> (and (fp.isInfinite {x}) (fp.isPositive {x})) (= {r} {x}))", "SqrtFact", r, Location.None);
        AddAssertion($"(=> (and (fp.gt {x} {zero}) (not (fp.isInfinite {x}))) " +
                     $"(and (fp.gt {r} {zero}) (not (fp.isInfinite {r})) (not (fp.isNaN {r}))))", "SqrtFact", r, Location.None);
        AddAssertion($"(=> (and (fp.geq {x} {one}) (not (fp.isInfinite {x}))) (fp.leq {r} {x}))", "SqrtFact", r, Location.None);
        AddAssertion($"(=> (and (fp.gt {x} {zero}) (fp.leq {x} {one})) (fp.geq {r} {x}))", "SqrtFact", r, Location.None);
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
