using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// <c>Spec.Sum(start, end, k =&gt; term)</c>. Each distinct term gets a function over exact integers (or reals for
/// <c>decimal</c>; floating-point numbers for <c>double</c> and <c>float</c>, added with <c>fp.add RNE</c> from +0.0 and
/// never overflowing), defined by <c>sum(s, e) = e &lt;= s ? 0 : sum(s, e - 1) + term(e - 1)</c>, where a <c>decimal</c>
/// <c>+</c> rounds as it does in code unless every partial sum certainly fits (#163). The function is
/// uninterpreted and the definition is stated as ground instances at each call (two steps, or all of a short constant
/// range), not as a quantified axiom: there is nothing for Z3 to unfold on its own, so no trigger loops and no deep
/// unfolding (Z3's <c>define-fun-rec</c> was tried first and unfolded bounded ranges hundreds of levels deep before
/// finding one-step proofs). One step is the fact a loop invariant <c>total == Spec.Sum(0, i, ...)</c> needs. At run
/// time Spec.Sum returns the exact sum and throws when it does not fit the result type, whatever the arithmetic mode,
/// so that is checked wherever the sum is evaluated.
/// </summary>
internal sealed partial class CfgSsaLowerer
{
    private const string SumStartParam = "ver-sum-s";
    private const string SumEndParam = "ver-sum-e";

    private int _specSumDepth;
    private int _sumFunctionCounter;

    /// <summary>The sum function made for each distinct term, by its definition.</summary>
    private readonly Dictionary<string, SumFunctionInfo> _sumFunctions = new(StringComparer.Ordinal);

    /// <summary>
    /// A sum function: its declaration, its one-step definition over the parameter names, and its extra parameters. When
    /// it adds exactly (not a decimal sum that may round), <see cref="Countdown"/> is the step at the start of the range
    /// (<c>f(s, e) = e &lt;= s ? 0 : term(s) + f(s + 1, e)</c>) and <see cref="Add"/> its addition, for the laws of #203.
    /// <see cref="Term"/> is what it adds, and <see cref="Kind"/> how: two functions of one kind and one term are the same sum.
    /// </summary>
    private sealed record SumFunctionInfo(string Name, string Declaration, string Unfolding, string[] ParamNames, bool BvIndex,
        string Add, string? Countdown, string Kind, string Term);

    /// <summary>
    /// Sum functions by the shape of their term with the sequences it reads taken out, each with those sequences. Two
    /// functions of one shape over different sequences get a frame lemma.
    /// </summary>
    private readonly Dictionary<string, List<(string Function, string[] Sequences)>> _sumShapes = new(StringComparer.Ordinal);

    /// <summary>
    /// Bound variables whose sort is known while their body is lowered (Spec.ForAll / Spec.Exists / Spec.Sum indices).
    /// A Spec.Sum term that mentions one is lifted: the variable becomes an extra parameter of its function.
    /// </summary>
    private readonly Dictionary<string, string> _binderSorts = new(StringComparer.Ordinal);

    private static readonly Regex BoundNameToken = new(@"(?<![A-Za-z0-9_\-.$])__ver_[A-Za-z0-9_]+", RegexOptions.CultureInvariant);

    private SmtTypedTerm LowerSpecSum(
        IInvocationOperation inv,
        string gamma,
        BlockEnv env,
        bool emitObligations,
        int inlineDepth)
    {
        var loc = inv.Syntax.GetLocation();
        var resultType = inv.TargetMethod.ReturnType;
        var intType = _compilation.GetSpecialType(SpecialType.System_Int32);
        var isDecimal = resultType.SpecialType == SpecialType.System_Decimal;
        var isFloat = resultType.SpecialType is SpecialType.System_Double or SpecialType.System_Single;
        if (resultType.SpecialType is not (SpecialType.System_Int32 or SpecialType.System_Int64 or SpecialType.System_Decimal) && !isFloat)
        {
            throw new ContractLoweringException($"Spec.Sum over '{resultType.Name}' is not supported in '{inv.Syntax}'.");
        }

        var startTerm = LowerExpression(GetOrderedArgOp(inv, 0), gamma, env, emitObligations, inlineDepth);
        var endTerm = LowerExpression(GetOrderedArgOp(inv, 1), gamma, env, emitObligations, inlineDepth);
        if (!TryExtractSingleParamLambda(GetOrderedArgOp(inv, 2), out var idxParam, out var termBody))
        {
            throw new ContractLoweringException($"Spec.Sum term must be a single-expression lambda in '{inv.Syntax}'.");
        }

        // The index of each nesting level has a fixed name, so the same term lowered twice (at a loop head and at its
        // back edge) gives the same text and so the same function.
        var idxVar = $"__ver_sk_{_specSumDepth}";
        var bv = _types.UseBitVec;
        var idxSort = bv ? "(_ BitVec 32)" : "Int";
        var startArg = bv ? _translator.ConvertTo(startTerm, intType).Term : _translator.IntTermForIndex(startTerm);
        var endArg = bv ? _translator.ConvertTo(endTerm, intType).Term : _translator.IntTermForIndex(endTerm);
        var inRange = bv
            ? $"(and (bvsge {idxVar} {startArg}) (bvslt {idxVar} {endArg}))"
            : $"(and (>= {idxVar} {startArg}) (< {idxVar} {endArg}))";

        SmtTypedTerm term;
        List<string> obligations;
        var reads = new List<(string Guard, SmtTypedTerm Element, int Level)>();
        _specSumDepth++;
        _inSpecQuantifierDepth++;
        _binderSorts[idxVar] = idxSort;
        _sumInstanceScopes.Push(OpenSumInstanceScope(keep: false));
        _sumElementReads.Push(reads);
        try
        {
            (term, obligations) = LowerLambdaInQuantifier(
                idxParam!, termBody!, new SmtTypedTerm(idxVar, intType), CombineAnd(gamma, inRange), env, inlineDepth);
        }
        finally
        {
            _sumElementReads.Pop();
            _sumInstanceScopes.Pop();
            _binderSorts.Remove(idxVar);
            _inSpecQuantifierDepth--;
            _specSumDepth--;
        }

        if (ChecksThrowingOperations(emitObligations))
        {
            EmitQuantifiedLambdaObligations(idxVar, inRange, obligations, loc, gamma, idxSort);
        }

        // The value: the term converted to the result type (an int term of a long sum). Under [CheckedArithmetic] that is a
        // bit-vector and the value function adds with bvadd, so a loop's step stays in bit-vectors; the exact sum, for the
        // overflow check, is then a second function over bit-vectors twice as wide, where fewer than 2^32 terms cannot
        // overflow. The two agree whenever the check holds.
        var converted = _translator.ConvertTo(term, resultType);
        var valueSort = _types.GetSort(resultType);
        var valueIsBv = ContractExpressionTranslator.IsBitVecSort(valueSort);
        // The parameters have fixed names too, so a sum under one quantifier is the same function as under another.
        var lifted = LiftedBinders($"(let (({idxVar} 0)) {converted.Term})", idxVar, inv);
        var extra = lifted.Select((b, i) => new SumParam("__ver_sp_" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), _binderSorts[b], b, null)).ToList();
        var definition = extra.Aggregate(converted.Term, (text, param) => SubstituteIndex(text, param.Argument, param.Name));
        var args = string.Concat(extra.Select(p => " " + p.Argument));

        var width = resultType.SpecialType == SpecialType.System_Int32 ? 32 : 64;
        // A decimal sum adds with decimal +, which rounds (#163), unless every partial sum certainly fits (see
        // ExactDecimalSumShape); then it is the exact sum, and its size and scale are known.
        var sumScale = 0;
        var sumBound = System.Numerics.BigInteger.Zero;
        var roundedDecimal = isDecimal && !ExactDecimalSumShape(converted.Term, out sumScale, out sumBound);
        var valueFn = SumFunction(valueSort, definition, idxVar, idxSort, extra, roundedDecimal);
        var exactFn = valueIsBv
            ? SumFunction($"(_ BitVec {2 * width})", $"((_ sign_extend {width}) {definition})", idxVar, idxSort, extra, roundedDecimal: false)
            : valueFn;
        var termReads = SumTermReads(idxVar, reads);
        _sumTermReads[valueFn] = termReads;
        _sumTermReads[exactFn] = termReads;
        var valueSum = $"({valueFn} {startArg} {endArg}{args})";
        var exactSum = $"({exactFn} {startArg} {endArg}{args})";
        // The call, and the call one unfolding of it makes (the sum without its last term).
        var previousEnd = bv ? $"(bvsub {endArg} (_ bv1 32))" : $"(- {endArg} 1)";
        foreach (var fn in exactFn == valueFn ? new[] { valueFn } : new[] { valueFn, exactFn })
        {
            EmitSumUnfolding(fn, startArg, endArg, args, loc);
            EmitSumOfBuiltSequences(fn, startArg, endArg, args, loc);
            EmitSumCongruence(fn, startArg, endArg, args, loc);
            EmitSumCongruence(fn, startArg, previousEnd, args, loc);
            EmitSumLinks(fn, startArg, endArg, loc);
            EmitSumOfSorted(fn, startArg, endArg, loc);
            // int, long and decimal sums that never round add exactly (#203); a sum that may round (a decimal one, or any
            // double or float sum: fp.add is not associative) gets neither law.
            if (!roundedDecimal && !isFloat)
            {
                EmitSumCountdown(fn, startArg, endArg, args, loc);
                EmitSumSplitLaw(fn, startArg, endArg, args, loc);
            }
        }

        if (!bv)
        {
            EmitSumFrameLemmas(valueFn, valueSort, definition, idxVar, extra);
        }

        // A double or float sum cannot overflow: fp.add rounds to infinity, as the loop does, and nothing throws.
        if (!isFloat && ChecksThrowingOperations(emitObligations) && !WidenedTermsAlwaysFit(termBody!, resultType))
        {
            string fits;
            string what = isDecimal ? "decimal.MinValue..MaxValue" : width == 32 ? "int" : "long";
            if (isDecimal)
            {
                fits = $"(and (<= {DecimalMinTerm} {exactSum}) (<= {exactSum} {DecimalMaxTerm}))";
            }
            else if (valueIsBv)
            {
                System.Numerics.BigInteger min = width == 32 ? int.MinValue : long.MinValue;
                System.Numerics.BigInteger max = width == 32 ? int.MaxValue : long.MaxValue;
                fits = $"(and (bvsle {BvLiteral(min, 2 * width)} {exactSum}) (bvsle {exactSum} {BvLiteral(max, 2 * width)}))";
            }
            else
            {
                TryGetIntegralRange(resultType, out var range);
                fits = InRange(exactSum, range);
            }

            // What every real run satisfies: the bounds are ints, and each term is a value of its own type, so n terms add
            // up to between n * min and n * max of that type. That holds by induction, which Z3 cannot do, so it is
            // stated here (linear in n, so only with integers; with bit-vectors it would be a 128-bit multiplication).
            // It can only help when the term's type is narrower than the result's (byte terms of an int sum); otherwise
            // it is left out, because it makes Z3 unfold the sum far deeper for nothing.
            var premise = valueIsBv
                ? null
                : SumRangePremise(_translator.IntTermForIndex(startTerm), _translator.IntTermForIndex(endTerm), exactSum, termBody!, resultType, isDecimal)
                  ?? (bv ? null : SumItemRulePremise(startArg, endArg, exactSum, converted.Term, idxVar, termReads, lifted.Count > 0, resultType, isDecimal, loc));
            EmitSafetyObligation("Overflow", $"Spec.Sum must fit in {what} (it throws OverflowException otherwise)", loc, gamma,
                premise is null ? fits : $"(=> {premise} {fits})");
        }

        if (isDecimal && !roundedDecimal)
        {
            RecordDecimalShape(valueSum, sumScale, sumBound);
        }

        return new SmtTypedTerm(valueSum, resultType);
    }

    /// <summary>
    /// When every term of a decimal sum is a multiple of <c>10^-s</c> and at most <c>B</c> in size (see
    /// <c>TryGetDecimalShape</c>), each partial sum of fewer than 2^32 terms is a multiple of <c>10^-s</c> and at most
    /// <c>(2^32 - 1) * B</c>; when that fits 96 bits at scale <c>s</c>, every partial sum is a decimal, so decimal +
    /// never rounds and the sum is exact (long terms, for example: <c>(2^32 - 1) * 2^63 &lt; 2^96</c>).
    /// </summary>
    private bool ExactDecimalSumShape(string termAtIndex, out int scale, out System.Numerics.BigInteger bound)
    {
        var maxCount = (System.Numerics.BigInteger.One << 32) - 1;
        bound = System.Numerics.BigInteger.Zero;
        if (!TryGetDecimalShape(termAtIndex, out scale, out var termBound)) return false;
        bound = maxCount * termBound;
        return bound * System.Numerics.BigInteger.Pow(10, scale) < (System.Numerics.BigInteger.One << 96);
    }

    /// <summary>
    /// A range has fewer than 2^32 indices, so when each term's own type is narrow enough (int terms of a long sum, long
    /// terms of a decimal sum) no sum can leave the result type, and there is nothing to check.
    /// </summary>
    private bool WidenedTermsAlwaysFit(IOperation termBody, ITypeSymbol resultType)
    {
        if (!TryGetTermRange(termBody, out var lo, out var hi) ||
            !TryGetValueRange(resultType, out var resultLo, out var resultHi))
        {
            return false;
        }

        var maxCount = (System.Numerics.BigInteger.One << 32) - 1;
        var lowest = maxCount * System.Numerics.BigInteger.Min(lo, System.Numerics.BigInteger.Zero);
        var highest = maxCount * System.Numerics.BigInteger.Max(hi, System.Numerics.BigInteger.Zero);
        return resultLo <= lowest && highest <= resultHi;
    }

    private static string BvLiteral(System.Numerics.BigInteger value, int bits)
    {
        var modulus = System.Numerics.BigInteger.One << bits;
        var pattern = value.Sign < 0 ? value + modulus : value;
        return $"(_ bv{pattern.ToString(System.Globalization.CultureInfo.InvariantCulture)} {bits})";
    }

    /// <summary>
    /// The whole numbers a term's value lies between: a constant's own value, both arms of a <c>? :</c>, or the range of the
    /// type it has before widening numeric conversions (which keep the value), such as int in <c>(long)xs[k]</c>.
    /// </summary>
    private bool TryGetTermRange(IOperation termBody, out System.Numerics.BigInteger lo, out System.Numerics.BigInteger hi)
    {
        var natural = termBody;
        while (natural is IConversionOperation conv && conv.Operand.Type is { } from && conv.Type is { } to &&
               _compilation.ClassifyCommonConversion(from, to) is { IsImplicit: true, IsNumeric: true })
        {
            natural = conv.Operand;
        }

        if (natural is IConditionalOperation { WhenFalse: { } whenFalse } choice)
        {
            var otherKnown = TryGetTermRange(whenFalse, out var otherLo, out var otherHi);
            var known = TryGetTermRange(choice.WhenTrue, out lo, out hi) && otherKnown;
            lo = System.Numerics.BigInteger.Min(lo, otherLo);
            hi = System.Numerics.BigInteger.Max(hi, otherHi);
            return known;
        }

        if (natural.ConstantValue is { HasValue: true, Value: decimal or int or long })
        {
            var value = Convert.ToDecimal(natural.ConstantValue.Value, System.Globalization.CultureInfo.InvariantCulture);
            lo = new System.Numerics.BigInteger(decimal.Floor(value));
            hi = new System.Numerics.BigInteger(decimal.Ceiling(value));
            return true;
        }

        return TryGetValueRange(natural.Type, out lo, out hi);
    }

    /// <summary>The ground calls of each sum function made so far: start, end and the extra arguments.</summary>
    private readonly Dictionary<string, List<(string Start, string End, string Args)>> _sumCalls = new(StringComparer.Ordinal);

    /// <summary>
    /// Congruence, stated for this call against each earlier call of the same function: equal bounds give equal sums.
    /// Z3 knows this, but its arithmetic may tell it late that two bounds are equal (a loop's <c>i</c> and the length,
    /// at the exit). As an explicit implication the equality of the bounds is a literal that arithmetic decides at once.
    /// It is a tautology, so it is safe anywhere.
    /// </summary>
    private void EmitSumCongruence(string function, string start, string end, string args, Location loc)
    {
        if (_inQuantifierDepth > 0 || _assertionBinders.Count > 0 ||
            BoundNameToken.IsMatch(start) || BoundNameToken.IsMatch(end) || BoundNameToken.IsMatch(args))
        {
            return;
        }

        if (!_sumCalls.TryGetValue(function, out var calls))
        {
            calls = new List<(string, string, string)>();
            _sumCalls[function] = calls;
        }

        if (calls.Any(c => c.Start == start && c.End == end && c.Args == args)) return;
        foreach (var (otherStart, otherEnd, otherArgs) in calls.Where(c => c.Args == args))
        {
            var same = new List<string>();
            if (otherStart != start) same.Add($"(= {otherStart} {start})");
            if (otherEnd != end) same.Add($"(= {otherEnd} {end})");
            var condition = same.Count == 1 ? same[0] : $"(and {string.Join(" ", same)})";
            AssumeModelled(
                $"(=> {condition} (= ({function} {otherStart} {otherEnd}{args}) ({function} {start} {end}{args})))",
                PremiseKind.SumCongruence, "Spec.Sum over equal bounds", loc);
        }

        calls.Add((start, end, args));
    }

    /// <summary>An extra parameter of a sum function: a lifted bound variable, or a sequence the term reads.</summary>
    /// <param name="Name">The parameter's name in the definition.</param>
    /// <param name="Sort">Its SMT sort.</param>
    /// <param name="Argument">What the call passes for it.</param>
    /// <param name="FrameElements">For a sequence the term reads only at the index (<c>xs[k]</c>): its element accessor.</param>
    private sealed record SumParam(string Name, string Sort, string Argument, string? FrameElements);

    /// <summary>
    /// The sum function for this term, declared once per distinct definition: an uninterpreted function whose meaning is
    /// given by unfolding instances (<see cref="EmitSumUnfolding"/>) of <c>f(s, e) = e &lt;= s ? 0 : f(s, e - 1) + term(e - 1)</c>.
    /// </summary>
    private string SumFunction(string sort, string termAtIndex, string idxVar, string idxSort, IReadOnlyList<SumParam> extra, bool roundedDecimal)
    {
        var bvIndex = idxSort != "Int";
        var empty = bvIndex ? $"(bvsle {SumEndParam} {SumStartParam})" : $"(<= {SumEndParam} {SumStartParam})";
        var previous = bvIndex ? $"(bvsub {SumEndParam} (_ bv1 32))" : $"(- {SumEndParam} 1)";
        var (zero, add) = sort switch
        {
            // double and float: from +0.0, one fp.add RNE per term in increasing order, as the run-time Spec.Sum adds.
            _ when SmtFloat.IsFloatSort(sort) => (SmtFloat.PositiveZero(sort), "fp.add RNE"),
            "Real" => ("0.0", "+"),
            "Int" => ("0", "+"),
            // "(_ BitVec n)"
            _ => ($"(_ bv0 {sort.Substring(10, sort.Length - 11)})", "bvadd"),
        };
        var termAtLast = $"(let (({idxVar} {previous})) {termAtIndex})";
        var next = bvIndex ? $"(bvadd {SumStartParam} (_ bv1 32))" : $"(+ {SumStartParam} 1)";
        var termAtFirst = $"(let (({idxVar} {SumStartParam})) {termAtIndex})";
        var paramDecls = string.Concat(extra.Select(p => $" ({p.Name} {p.Sort})"));
        var paramNames = string.Concat(extra.Select(p => " " + p.Name));

        var key = $"{sort}|{idxSort}|{paramDecls}|{termAtLast}|{(roundedDecimal ? "rounded" : "exact")}";
        if (!_sumFunctions.TryGetValue(key, out var fn))
        {
            var name = $"ver-sum-{++_sumFunctionCounter}";
            var declaration = $"(declare-fun {name} ({idxSort} {idxSort}{string.Concat(extra.Select(p => " " + p.Sort))}) {sort})";
            var prefix = $"({name} {SumStartParam} {previous}{paramNames})";
            string unfolding;
            if (roundedDecimal)
            {
                // decimal +, as the run-time Spec.Sum adds (one term at a time, in increasing order): the rounding of the
                // exact step, the same function as a loop's total += term, with the facts every rounding satisfies.
                var exactStep = $"(+ {prefix} {termAtLast})";
                var rounded = DecimalRoundingTerm("ver-dec-add", exactStep);
                LinkRounding("ver-dec-add");
                unfolding =
                    $"(and (= ({name} {SumStartParam} {SumEndParam}{paramNames}) (ite {empty} {zero} {rounded})) " +
                    $"{DecimalRoundingFacts(exactStep, rounded, new[] { prefix, termAtLast }, integerBounds: false)})";
            }
            else
            {
                unfolding =
                    $"(= ({name} {SumStartParam} {SumEndParam}{paramNames}) " +
                    $"(ite {empty} {zero} ({add} {prefix} {termAtLast})))";
            }
            // Exact addition (integers, bit-vectors that wrap, decimal terms that never round) is associative, so the sum
            // can be unfolded from its start too. A decimal + that rounds, and fp.add, are not: no countdown step (and no
            // split law).
            var countdown = roundedDecimal || SmtFloat.IsFloatSort(sort) ? null :
                $"(= ({name} {SumStartParam} {SumEndParam}{paramNames}) " +
                $"(ite {empty} {zero} ({add} {termAtFirst} ({name} {next} {SumEndParam}{paramNames}))))";
            fn = new SumFunctionInfo(name, declaration, unfolding, extra.Select(p => p.Name).ToArray(), bvIndex, add, countdown,
                KindOfSum(sort, idxSort, idxVar, roundedDecimal), termAtIndex);
            LinkSumFunctions(fn);
            _sumFunctions[key] = fn;
        }

        // A rolled-back attempt (see EmitSequenceElementAssumptions) may have dropped the declaration: declare it again.
        if (!_decls.Contains(fn.Declaration))
        {
            _decls.Add(fn.Declaration);
        }

        return fn.Name;
    }

    /// <summary>
    /// Unfolding instances for a call: the definition at <c>(s, e)</c> and <c>(s, e - 1)</c>, and, when both bounds are
    /// constants and the range is short, at every shorter end down to <c>s</c>, so a constant sum is computed completely. A ground instance is
    /// a premise (it is true of the real sum, so it cannot make premises contradict). An instance that mentions the
    /// index of an enclosing <c>Spec.ForAll</c> / <c>Spec.Exists</c> is put inside that quantifier's body instead.
    /// One step is what a loop invariant needs; a fact that needs more steps over a range of unknown length is not
    /// proved (no induction), and its counterexample may then hold only of these instances, not of the real sum.
    /// </summary>
    private void EmitSumUnfolding(string function, string start, string end, string args, Location loc)
    {
        var fn = _sumFunctions.Values.First(f => f.Name == function);
        // Two steps, as a fuel of 2: the sum and the sum without its last term (so a range of at most one term is known).
        var ends = new List<string> { end, fn.BvIndex ? $"(bvsub {end} (_ bv1 32))" : $"(- {end} 1)" };
        if (TryParseIndexLiteral(start, fn.BvIndex, out var s) && TryParseIndexLiteral(end, fn.BvIndex, out var e) && e - s <= MaxUnfoldedConstantRange)
        {
            for (var k = e - 1; k >= s; k--)
            {
                ends.Add(FormatIndexLiteral(k, fn.BvIndex));
            }
        }

        var argList = args.Length == 0 ? Array.Empty<string>() : args.Substring(1).Split(' ');
        var bindings = string.Concat(fn.ParamNames.Select((p, i) => $" ({p} {argList[i]})"));
        foreach (var at in ends)
        {
            var instance = $"(let (({SumStartParam} {start}) ({SumEndParam} {at}){bindings}) {fn.Unfolding})";
            var ground = !BoundNameToken.IsMatch(start) && !BoundNameToken.IsMatch(at) && !BoundNameToken.IsMatch(args);
            if (ground && _assertionBinders.Count == 0)
            {
                if (_emittedSumUnfoldings.Add(instance))
                {
                    AssumeModelled(instance, PremiseKind.SumUnfolding, "Spec.Sum, one step of its definition", loc);
                    // The term this instance adds reads elements at at - 1: each is a value of its type, with its rules.
                    if (_sumTermReads.TryGetValue(function, out var reads))
                    {
                        EmitSumTermElementRules(reads, fn.BvIndex ? $"(bvsub {at} (_ bv1 32))" : $"(- {at} 1)", loc);
                    }
                }
            }
            else if (_sumInstanceScopes.Count > 0 && FreeBoundNames(instance).All(_sumInstanceScopes.Peek().Visible.Contains))
            {
                _sumInstanceScopes.Peek().Instances.Add(instance);
            }
        }
    }

    private const int MaxUnfoldedConstantRange = 64;

    /// <summary>The longest list built from known items whose sum is computed completely.</summary>
    private const int MaxBuiltSequenceLength = 16;

    /// <summary>
    /// A list built from <c>n</c> known items (<c>[a, b]</c>, <c>.Add(a).Add(b)</c>) has a length that is <c>n</c>, but the
    /// bound of a sum over it is written as its <c>Count</c>, so <see cref="EmitSumUnfolding"/> takes only two steps. For
    /// each length that a list built so far in this method has, the sum over that many terms is stated completely, and it
    /// is this sum when the bounds are that far apart. Both are true of every sum, whichever list the bound belongs to.
    /// </summary>
    private void EmitSumOfBuiltSequences(string function, string start, string end, string args, Location loc)
    {
        var insideQuantifier = _inQuantifierDepth > 0 || _assertionBinders.Count > 0;
        if (insideQuantifier || BoundNameToken.IsMatch(end) || BoundNameToken.IsMatch(args)) return;

        var bv = _sumFunctions.Values.First(f => string.Equals(f.Name, function, StringComparison.Ordinal)).BvIndex;
        if (!TryParseIndexLiteral(start, bv, out var s) || TryParseIndexLiteral(end, bv, out _)) return;

        // Up to one item, the two steps of EmitSumUnfolding are complete.
        foreach (var length in _knownConcreteSequences.Values.Select(items => items.Count).Where(n => n is > 1 and <= MaxBuiltSequenceLength).Distinct().OrderBy(n => n))
        {
            var known = FormatIndexLiteral(s + length, bv);
            EmitSumUnfolding(function, start, known, args, loc);
            EmitSumCongruence(function, start, known, args, loc);
        }
    }

    /// <summary>
    /// The step at the start of the range for this call (#203): <c>f(s, e) = e &lt;= s ? 0 : term(s) + f(s + 1, e)</c>, the
    /// fact a loop that counts down (<c>total == Spec.Sum(i, n, ...)</c> with <c>i--</c>) needs. It is true of an exact sum
    /// by induction on the range (addition is associative), so it is a premise like the unfolding at the end.
    /// </summary>
    private void EmitSumCountdown(string function, string start, string end, string args, Location loc)
    {
        var fn = _sumFunctions.Values.First(f => f.Name == function);
        if (fn.Countdown is null || _assertionBinders.Count > 0 ||
            BoundNameToken.IsMatch(start) || BoundNameToken.IsMatch(end) || BoundNameToken.IsMatch(args))
        {
            return;
        }

        var argList = args.Length == 0 ? Array.Empty<string>() : args.Substring(1).Split(' ');
        var bindings = string.Concat(fn.ParamNames.Select((p, i) => $" ({p} {argList[i]})"));
        var instance = $"(let (({SumStartParam} {start}) ({SumEndParam} {end}){bindings}) {fn.Countdown})";
        if (_emittedSumUnfoldings.Add(instance))
        {
            AssumeModelled(instance, PremiseKind.SumUnfolding, "Spec.Sum, one step from the start of its range", loc);
            if (_sumTermReads.TryGetValue(function, out var reads))
            {
                EmitSumTermElementRules(reads, start, loc);
            }
        }
    }

    /// <summary>
    /// A LINQ count is a sum of one for each item that matches: <c>Spec.Sum(0, n, k => p(xs[k]) ? 1 : 0)</c>. Stated with
    /// the function that such a <c>Spec.Sum</c> of <see langword="int"/> gets, so a contract may say what is counted (#469). Under
    /// [CheckedArithmetic] an int sum is a bit-vector and the count is an integer, so nothing is stated.
    /// </summary>
    private void AssumeCountIsSum(string count, string matches, string idxVar, string end, Location loc)
    {
        if (_types.GetSort(_compilation.GetSpecialType(SpecialType.System_Int32)) is not "Int" || _assertionBinders.Count > 0) return;

        // The index name of an outermost Spec.Sum, so that the same condition gives the same function.
        const string sumIdx = "__ver_sk_0";
        var term = SmtPrinter.Print(SmtTerm.Terms.Ite(SmtTerm.Raw(matches.Replace(idxVar, sumIdx), SmtSort.Bool), SmtTerm.Terms.IntLit(1), SmtTerm.Terms.IntLit(0)));
        var fn = SumFunction("Int", term, sumIdx, "Int", Array.Empty<SumParam>(), roundedDecimal: false);
        EmitSumUnfolding(fn, "0", end, "", loc);
        EmitSumCongruence(fn, "0", end, "", loc);
        EmitSumOfSorted(fn, "0", end, loc);
        var sum = SmtTerm.Terms.Call(fn, SmtSort.Int, SmtTerm.Terms.IntLit(0), SmtTerm.Raw(end, SmtSort.Int));
        AssumeModelled(SmtPrinter.Print(SmtTerm.Terms.Eq(SmtTerm.Raw(count, SmtSort.Int), sum)), PremiseKind.LinqCountAxiom, "Count is the sum of one for each match", loc);
    }

    /// <summary>The ground calls of each exactly-adding sum function, for the split law.</summary>
    private readonly Dictionary<string, List<(string Start, string End, string Args)>> _sumSplitCalls = new(StringComparer.Ordinal);

    /// <summary>At most this many earlier calls of one function are related to a new one by the split law.</summary>
    private const int MaxSplitPartners = 12;

    /// <summary>
    /// The split law, <c>a &lt;= b &lt;= c</c> implies <c>f(a, c) == f(a, b) + f(b, c)</c>, for this call and each earlier
    /// call of the same function (#203). It is true of an exact sum (int and long sums are exact integers, sums that wrap
    /// are exact modulo 2^n, and a decimal sum that never rounds is an exact rational), by induction on <c>c - b</c>. It
    /// is not stated for a decimal sum that may round, nor for floating-point sums: their addition is not associative.
    /// Two calls fit together when they share an end point (one ends where the other starts, or both start or both
    /// end at the same place); each case names at most one new sum, so the instances stay few and ground.
    /// </summary>
    private void EmitSumSplitLaw(string function, string start, string end, string args, Location loc)
    {
        var fn = _sumFunctions.Values.First(f => f.Name == function);
        if (fn.Countdown is null || _inQuantifierDepth > 0 || _assertionBinders.Count > 0 ||
            BoundNameToken.IsMatch(start) || BoundNameToken.IsMatch(end) || BoundNameToken.IsMatch(args))
        {
            return;
        }

        if (!_sumSplitCalls.TryGetValue(function, out var calls))
        {
            calls = new List<(string, string, string)>();
            _sumSplitCalls[function] = calls;
        }

        if (calls.Any(c => c.Start == start && c.End == end && c.Args == args)) return;
        string F(string s, string e) => $"({function} {s} {e}{args})";
        string Le(string a, string b) => fn.BvIndex ? $"(bvsle {a} {b})" : $"(<= {a} {b})";
        string Law(string a, string b, string c) => $"(= {F(a, c)} ({fn.Add} {F(a, b)} {F(b, c)}))";
        foreach (var (s2, e2, _) in calls.Where(c => c.Args == args).Reverse().Take(MaxSplitPartners))
        {
            var cases = new[]
            {
                // [start, end) then [s2, e2): the whole [start, e2).
                ($"(= {end} {s2})", Le(start, end), Le(s2, e2), Law(start, end, e2)),
                ($"(= {e2} {start})", Le(s2, e2), Le(start, end), Law(s2, start, end)),
                // The same start: the longer is the shorter and the rest.
                ($"(= {start} {s2})", Le(start, end), Le(end, e2), Law(s2, end, e2)),
                ($"(= {start} {s2})", Le(s2, e2), Le(e2, end), Law(start, e2, end)),
                // The same end: the longer is the rest and the shorter.
                ($"(= {end} {e2})", Le(s2, start), Le(start, end), Law(s2, start, e2)),
                ($"(= {end} {e2})", Le(start, s2), Le(s2, e2), Law(start, s2, end)),
            };
            foreach (var (meet, first, second, law) in cases)
            {
                if (IsFalseEquality(meet)) continue;
                var instance = $"(=> (and {meet} {first} {second}) {law})";
                if (_emittedSumUnfoldings.Add(instance))
                {
                    AssumeModelled(instance, PremiseKind.SumUnfolding, "Spec.Sum over a range split in two", loc);
                }
            }
        }

        calls.Add((start, end, args));
    }

    /// <summary>An equality of two different integer literals, which cannot hold.</summary>
    private static bool IsFalseEquality(string equality)
    {
        var m = Regex.Match(equality, @"^\(= (\S+) (\S+)\)$", RegexOptions.CultureInvariant);
        return m.Success && m.Groups[1].Value != m.Groups[2].Value &&
               long.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _) &&
               long.TryParse(m.Groups[2].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _);
    }

    /// <summary>
    /// The element reads made while the term of each Spec.Sum being lowered is lowered (see
    /// <c>EmitOnDemandElementAssumptions</c>): inside the term they cannot be assumed, because they mention its index.
    /// </summary>
    private readonly Stack<List<(string Guard, SmtTypedTerm Element, int Level)>> _sumElementReads = new();

    /// <summary>For each sum function, the elements its term reads (over the term's index only), with the index's name.</summary>
    private readonly Dictionary<string, SumTermRead[]> _sumTermReads = new(StringComparer.Ordinal);

    /// <summary>
    /// An element the term of a sum reads at <see cref="Index"/>, when it is there (in bounds, present), and how deep it
    /// was read (<see cref="_walkLevel"/>): it is assumed of again at that depth, not from the top (#402).
    /// </summary>
    private sealed record SumTermRead(string Index, string Guard, SmtTypedTerm Element, int Level);

    /// <summary>The reads that mention no bound variable but the term's own index (others cannot be assumed at the top level).</summary>
    private static SumTermRead[] SumTermReads(string idxVar, List<(string Guard, SmtTypedTerm Element, int Level)> reads) =>
        reads
            .Where(r => FreeBoundNames(r.Guard + " " + r.Element.Term).All(n => n == idxVar))
            .GroupBy(r => r.Guard + "|" + r.Element.Term, StringComparer.Ordinal)
            .Select(g => new SumTermRead(idxVar, g.First().Guard, g.First().Element, g.Max(r => r.Level)))
            .ToArray();

    /// <summary>
    /// The rules of each element the term reads, at one index (a ground term): every element is a value of its own type,
    /// so its TypeAlias <c>IsValid</c> and <c>[Invariant]</c>s hold, as they do wherever an element is read (#124).
    /// </summary>
    private void EmitSumTermElementRules(IEnumerable<SumTermRead> reads, string index, Location loc)
    {
        if (_inSpecQuantifierDepth > 0 || _inQuantifierDepth > 0 || _assertionBinders.Count > 0 || BoundNameToken.IsMatch(index)) return;
        var level = _walkLevel;
        try
        {
            foreach (var read in reads)
            {
                _walkLevel = read.Level;
                EmitOnDemandElementAssumptions(
                    SubstituteIndex(read.Guard, read.Index, index),
                    new SmtTypedTerm(SubstituteIndex(read.Element.Term, read.Index, index), read.Element.Type),
                    loc);
            }
        }
        finally
        {
            _walkLevel = level;
        }
    }

    /// <summary>The text with the sum index <paramref name="idxVar"/> replaced by <paramref name="value"/>. Nested binders have other names, so nothing shadows it.</summary>
    private static string SubstituteIndex(string text, string idxVar, string value) =>
        Regex.Replace(text, $@"(?<![A-Za-z0-9_\-.$]){Regex.Escape(idxVar)}(?![A-Za-z0-9_])", _ => value, RegexOptions.CultureInvariant);

    private readonly HashSet<string> _emittedSumUnfoldings = new(StringComparer.Ordinal);

    /// <summary>
    /// Unfolding instances for sums inside the Spec.ForAll / Spec.Exists body being lowered (see LowerSpecQuantifier),
    /// with the bound variables in scope there. An instance that mentions any other bound variable is dropped. The term
    /// of a Spec.Sum opens a scope that keeps nothing: a number has no place for a fact.
    /// </summary>
    private readonly Stack<(List<string> Instances, HashSet<string> Visible)> _sumInstanceScopes = new();

    private (List<string> Instances, HashSet<string> Visible) OpenSumInstanceScope(bool keep) =>
        (new List<string>(), keep ? new HashSet<string>(_binderSorts.Keys, StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal));

    private static bool TryParseIndexLiteral(string term, bool bv, out long value)
    {
        value = 0;
        if (bv)
        {
            var m = Regex.Match(term, @"^\(_ bv(\d+) 32\)$", RegexOptions.CultureInvariant);
            if (!m.Success || !ulong.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var raw)) return false;
            value = unchecked((int)(uint)raw);
            return true;
        }

        var neg = Regex.Match(term, @"^\(- (\d+)\)$", RegexOptions.CultureInvariant);
        if (neg.Success && long.TryParse(neg.Groups[1].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n))
        {
            value = -n;
            return true;
        }

        return long.TryParse(term, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out value);
    }

    private static string FormatIndexLiteral(long value, bool bv) =>
        bv
            ? $"(_ bv{unchecked((uint)(int)value).ToString(System.Globalization.CultureInfo.InvariantCulture)} 32)"
            : value < 0 ? $"(- {(-value).ToString(System.Globalization.CultureInfo.InvariantCulture)})" : value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Frame lemma (true by induction on the range), for two sum functions whose terms differ only in the sequence they
    /// read, and read it only at the index: over any <c>[s, e)</c> the two sums are equal unless the sequences differ
    /// somewhere in it. It lets the sum over <c>xs.Add(x)</c> below the old length be matched with the sum over
    /// <c>xs</c>. The place where they differ is a Skolem function, and the trigger needs both sums to be present
    /// already, so the lemma adds no new sums and cannot loop.
    /// </summary>
    private void EmitSumFrameLemmas(string function, string sort, string term, string idxVar, IReadOnlyList<SumParam> extra)
    {
        if (_inQuantifierDepth > 0 || _assertionBinders.Count > 0) return;

        var sequences = new List<SumParam>();
        var shape = LiftSequences(term, idxVar, sequences);
        if (sequences.Count == 0 || sequences.Any(q => BoundNameToken.IsMatch(q.Argument))) return;

        var paramDecls = string.Concat(extra.Select(p => $" ({p.Name} {p.Sort})"));
        var key = $"{sort}|{paramDecls}|{shape}";
        if (!_sumShapes.TryGetValue(key, out var family))
        {
            family = new List<(string, string[])>();
            _sumShapes[key] = family;
        }

        var mine = sequences.Select(q => q.Argument).ToArray();
        if (family.Any(f => f.Function == function)) return;

        var paramNames = string.Concat(extra.Select(p => " " + p.Name));
        foreach (var (otherFunction, theirs) in family)
        {
            var differing = Enumerable.Range(0, mine.Length).Where(i => mine[i] != theirs[i]).ToList();
            if (differing.Count != 1 || sequences[differing[0]].FrameElements is not { } elements) continue;

            var at = differing[0];
            var witness = $"{function}-vs-{otherFunction}";
            _decls.Add($"(declare-fun {witness} (Int Int{string.Concat(extra.Select(p => " " + p.Sort))}) Int)");
            var app = $"({function} {SumStartParam} {SumEndParam}{paramNames})";
            var otherApp = $"({otherFunction} {SumStartParam} {SumEndParam}{paramNames})";
            var w = $"({witness} {SumStartParam} {SumEndParam}{paramNames})";
            _sumFrameLemmas.Add((function, otherFunction,
                $"(forall (({SumStartParam} Int) ({SumEndParam} Int){paramDecls}) " +
                $"(! (or (= {app} {otherApp}) (and (<= {SumStartParam} {w}) (< {w} {SumEndParam}) " +
                $"(not (= (select ({elements} {mine[at]}) {w}) (select ({elements} {theirs[at]}) {w}))))) " +
                $":pattern ({app} {otherApp})))"));
        }

        family.Add((function, mine));
    }

    /// <summary>
    /// Frame lemmas, with the two functions each relates. They are not premises of the method: each is added to the goals
    /// that mention both functions (see <see cref="WithSumFrameLemmas"/>), so the vacuity check, which asks Z3 for a
    /// model of the premises, never has to satisfy a quantifier. Leaving a lemma out of it is sound: the lemma is a
    /// theorem (its Skolem function can always be chosen), so it cannot turn satisfiable premises into contradictory ones.
    /// </summary>
    private readonly List<(string A, string B, string Lemma)> _sumFrameLemmas = new();

    /// <summary>The goal, assuming each frame lemma about two sum functions that the obligation mentions.</summary>
    private string WithSumFrameLemmas(string goalTerm, string gamma, string preamble)
    {
        if (_sumFrameLemmas.Count == 0) return goalTerm;
        bool Mentions(string fn) =>
            goalTerm.Contains("(" + fn + " ", StringComparison.Ordinal) ||
            gamma.Contains("(" + fn + " ", StringComparison.Ordinal) ||
            preamble.Contains("(" + fn + " ", StringComparison.Ordinal);
        var lemmas = _sumFrameLemmas.Where(l => Mentions(l.A) && Mentions(l.B)).Select(l => l.Lemma).ToList();
        return lemmas.Count == 0 ? goalTerm : $"(=> (and {string.Join(" ", lemmas)}) {goalTerm})";
    }

    private static readonly Regex SequenceElements = new(@"\(seq_elems_(\d+) ", RegexOptions.CultureInvariant);

    /// <summary>
    /// The term with each sequence it reads (<c>(seq_elems_N X)</c>, <c>X</c> free of bound variables) replaced by a
    /// placeholder, so terms that differ only in those sequences have the same shape. <paramref name="sequences"/> gets
    /// each one, with its element accessor when every use of it is its element at the index.
    /// </summary>
    private static string LiftSequences(string term, string idxVar, List<SumParam> sequences)
    {
        var found = new List<(string Seq, string Id)>();
        foreach (Match m in SequenceElements.Matches(term))
        {
            var arg = ReadSmtForm(term, m.Index + m.Length);
            if (arg is null || arg.Contains("__ver_", StringComparison.Ordinal) || arg.Contains("ver-sum-", StringComparison.Ordinal)) continue;
            if (!found.Any(f => f.Seq == arg)) found.Add((arg, m.Groups[1].Value));
        }

        // Longest first, so a sequence inside another one is not replaced first. Placeholders are numbered in order of
        // first appearance, so equal shapes get equal text.
        var ordered = found.OrderBy(f => term.IndexOf(f.Seq, StringComparison.Ordinal)).ToList();
        var names = ordered.Select((f, i) => (f.Seq, f.Id, Name: $"ver-sum-q{i}")).ToList();
        foreach (var (seq, id, name) in names.OrderByDescending(f => f.Seq.Length))
        {
            term = seq.StartsWith("(", StringComparison.Ordinal)
                ? term.Replace(seq, name)
                : Regex.Replace(term, $@"(?<=[\s(]){Regex.Escape(seq)}(?=[\s)])", name, RegexOptions.CultureInvariant);
        }

        foreach (var (seq, id, name) in names)
        {
            var elements = $"seq_elems_{id}";
            var uses = Regex.Matches(term, $@"(?<=[\s(]){Regex.Escape(name)}(?=[\s)])", RegexOptions.CultureInvariant).Count;
            var atIndex = CountOccurrences(term, $"(select ({elements} {name}) {idxVar})");
            sequences.Add(new SumParam(name, $"Seq_{id}", seq, uses > 0 && uses == atIndex ? elements : null));
        }

        return term;
    }

    private static int CountOccurrences(string text, string part)
    {
        var count = 0;
        for (var i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + part.Length, StringComparison.Ordinal))
        {
            count++;
        }
        return count;
    }

    /// <summary>The SMT form (an atom or a balanced parenthesised term) that starts at <paramref name="start"/>.</summary>
    private static string? ReadSmtForm(string text, int start)
    {
        if (start >= text.Length) return null;
        if (text[start] != '(')
        {
            var end = start;
            while (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] != '(' && text[end] != ')') end++;
            return end > start ? text.Substring(start, end - start) : null;
        }

        var depth = 0;
        for (var i = start; i < text.Length; i++)
        {
            if (text[i] == '"') return null; // a string literal: do not try to parse it
            if (text[i] == '(') depth++;
            else if (text[i] == ')' && --depth == 0) return text.Substring(start, i - start + 1);
        }
        return null;
    }

    /// <summary>
    /// <c>start</c> and <c>end</c> are ints and, when the range is not empty, the sum is between <c>(end - start) * min</c>
    /// and <c>(end - start) * max</c> of the term's own type. Null when that type has no known range, or is not
    /// narrower than the result type (then the fact cannot help).
    /// </summary>
    private string? SumRangePremise(string startInt, string endInt, string exactSum, IOperation termBody, ITypeSymbol resultType, bool isDecimal)
    {
        if (!TryGetTermRange(termBody, out var lo, out var hi) ||
            !TryGetValueRange(resultType, out var resultLo, out var resultHi) ||
            (lo <= resultLo && resultHi <= hi))
        {
            return null;
        }

        const string intMin = "(- 2147483648)";
        const string intMax = "2147483647";
        var bounds = $"(and (<= {intMin} {startInt}) (<= {startInt} {intMax}) (<= {intMin} {endInt}) (<= {endInt} {intMax}))";
        var count = isDecimal ? $"(to_real (- {endInt} {startInt}))" : $"(- {endInt} {startInt})";
        var loTerm = isDecimal ? ToRealLiteral(lo) : FormatSmtInt(lo);
        var hiTerm = isDecimal ? ToRealLiteral(hi) : FormatSmtInt(hi);
        return $"(and {bounds} (=> (< {startInt} {endInt}) (and (<= (* {count} {loTerm}) {exactSum}) (<= {exactSum} (* {count} {hiTerm})))))";
    }

    private int _sumWitnessCounter;

    /// <summary>
    /// When the term reads elements whose types have rules (TypeAlias <c>IsValid</c>, <c>[Invariant]</c>s, enums), those
    /// rules may bound every term. A range has fewer than 2^32 indices, so terms within <c>[L, H]</c>, the result type's
    /// range divided by 2^32 - 1, always add up to a value that fits. The premise says so for one index <c>w</c>: if the
    /// term at <c>w</c> is within <c>[L, H]</c> (or <c>w</c> is outside the range), the sum is between
    /// <c>n * L</c> and <c>n * H</c>. <c>w</c> is a fresh constant, so it stands for the index where a term is out of
    /// bounds when there is one (a Skolem constant: the real run, with that choice of <c>w</c>, satisfies the premise),
    /// and the element rules at <c>w</c> are assumed like those of any other element read. No quantifier is needed.
    /// Only at the top level (no lifted binders), with an Int or Real sum. Null when it cannot help.
    /// </summary>
    private string? SumItemRulePremise(
        string startInt, string endInt, string exactSum, string termAtIndex, string idxVar,
        IReadOnlyList<SumTermRead> reads, bool hasLiftedBinders, ITypeSymbol resultType, bool isDecimal, Location loc)
    {
        if (hasLiftedBinders || _inSpecQuantifierDepth > 0 || _inQuantifierDepth > 0 || _assertionBinders.Count > 0 ||
            BoundNameToken.IsMatch(startInt) || BoundNameToken.IsMatch(endInt) ||
            !reads.Any(r => HasElementRules(r.Element.Type)) ||
            !TryGetValueRange(resultType, out var resultLo, out var resultHi))
        {
            return null;
        }

        var maxCount = (System.Numerics.BigInteger.One << 32) - 1;
        var hi = System.Numerics.BigInteger.Divide(resultHi, maxCount);
        var lo = -System.Numerics.BigInteger.Divide(-resultLo, maxCount);
        if (hi.Sign <= 0 || lo.Sign >= 0) return null;

        var w = $"ver-sum-w-{++_sumWitnessCounter}";
        _decls.Add($"(declare-const {w} Int)");
        EmitSumTermElementRules(reads, w, loc);

        var termAtW = SubstituteIndex(termAtIndex, idxVar, w);
        var loTerm = isDecimal ? ToRealLiteral(lo) : FormatSmtInt(lo);
        var hiTerm = isDecimal ? ToRealLiteral(hi) : FormatSmtInt(hi);
        const string intMin = "(- 2147483648)";
        const string intMax = "2147483647";
        var bounds = $"(and (<= {intMin} {startInt}) (<= {startInt} {intMax}) (<= {intMin} {endInt}) (<= {endInt} {intMax}))";
        var count = isDecimal ? $"(to_real (- {endInt} {startInt}))" : $"(- {endInt} {startInt})";
        var termInBounds = $"(=> (and (<= {startInt} {w}) (< {w} {endInt})) (and (<= {loTerm} {termAtW}) (<= {termAtW} {hiTerm})))";
        return $"(=> {termInBounds} (and {bounds} (=> (< {startInt} {endInt}) (and (<= (* {count} {loTerm}) {exactSum}) (<= {exactSum} (* {count} {hiTerm}))))))";
    }

    /// <summary>A value of this type is assumed to satisfy a rule when it is read (see <c>EmitOnDemandElementAssumptions</c>).</summary>
    private bool HasElementRules(ITypeSymbol type) =>
        type.TypeKind == TypeKind.Enum || CalendarArithmetic.Classify(type) != CalendarTypeKind.None || HasValidityRule(type);

    private static readonly System.Numerics.BigInteger DecimalMaxInteger = System.Numerics.BigInteger.Parse("79228162514264337593543950335", System.Globalization.CultureInfo.InvariantCulture);

    private static bool TryGetValueRange(ITypeSymbol? type, out System.Numerics.BigInteger lo, out System.Numerics.BigInteger hi)
    {
        (lo, hi) = type?.SpecialType switch
        {
            SpecialType.System_SByte => (sbyte.MinValue, sbyte.MaxValue),
            SpecialType.System_Byte => (byte.MinValue, byte.MaxValue),
            SpecialType.System_Int16 => (short.MinValue, short.MaxValue),
            SpecialType.System_UInt16 => (ushort.MinValue, ushort.MaxValue),
            SpecialType.System_Char => (char.MinValue, char.MaxValue),
            SpecialType.System_Int32 => (int.MinValue, int.MaxValue),
            SpecialType.System_UInt32 => (uint.MinValue, uint.MaxValue),
            SpecialType.System_Int64 => (long.MinValue, long.MaxValue),
            SpecialType.System_UInt64 => (ulong.MinValue, ulong.MaxValue),
            SpecialType.System_Decimal => (-DecimalMaxInteger, DecimalMaxInteger),
            _ => (System.Numerics.BigInteger.One, System.Numerics.BigInteger.Zero),
        };
        return lo <= hi;
    }

    private static string FormatSmtInt(System.Numerics.BigInteger value) =>
        value.Sign < 0
            ? $"(- {(-value).ToString(System.Globalization.CultureInfo.InvariantCulture)})"
            : value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string ToRealLiteral(System.Numerics.BigInteger value) =>
        value.Sign < 0
            ? $"(- {(-value).ToString(System.Globalization.CultureInfo.InvariantCulture)}.0)"
            : value.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".0";

    /// <summary>The bound-variable names (<c>__ver_...</c>) that <paramref name="text"/> mentions but does not bind itself.</summary>
    private static SortedSet<string> FreeBoundNames(string text)
    {
        var free = new SortedSet<string>(StringComparer.Ordinal);
        var boundInside = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in BoundNameToken.Matches(text))
        {
            // A name right after '(' is declared there (forall/exists/let binder), so it is bound inside the text.
            if (m.Index > 0 && text[m.Index - 1] == '(')
            {
                boundInside.Add(m.Value);
            }
            else
            {
                free.Add(m.Value);
            }
        }

        free.ExceptWith(boundInside);
        return free;
    }

    /// <summary>
    /// The bound variables of enclosing quantifiers that <paramref name="body"/> mentions, in the order it first mentions them. A sum
    /// function is declared at the top level, so they become its parameters. A bound variable whose sort is not
    /// known (the element of a LINQ lambda, for example) cannot be lifted, so that use is rejected.
    /// </summary>
    private List<string> LiftedBinders(string body, string ownIndex, IInvocationOperation inv)
    {
        var lifted = new List<string>();
        var free = FreeBoundNames(body);
        foreach (var name in BoundNameToken.Matches(body).Cast<Match>().Select(m => m.Value).Distinct(StringComparer.Ordinal).Where(free.Contains))
        {
            if (name == ownIndex) continue;
            if (!_binderSorts.ContainsKey(name))
            {
                throw new ContractLoweringException(
                    $"Spec.Sum inside the lambda of a LINQ query (such as xs.All(...)) is not supported in '{inv.Syntax}'. Use Spec.ForAll over the indices instead.");
            }
            lifted.Add(name);
        }

        return lifted;
    }
}
