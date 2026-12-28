using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

// Pure LINQ over immutable sequences (#202, part 4), on top of the pipeline of ImmutableQueries.cs (a source sequence, an item
// at each index, a filter, a count).
//
// Steps: Take, Skip, Concat, Append, Prepend, Reverse and Zip move indexes, so they follow only a pipeline with no filter (no
// Where or Distinct before them; VER101 otherwise). Distinct is a filter: an item is kept when no earlier kept item equals it
// (EqualityComparer<T>.Default, as Contains compares).
//
// Ends: First, Last, Single (and OrDefault), ElementAt (and OrDefault), Min, Max and Sum, besides Any, All and Count. Where an end
// must find an item (First of a filtered query), the index it finds is a fresh value with a definition that has exactly one
// solution for any sequence. Enumerable.Sum over int and long adds in order with checked arithmetic, so it throws when a partial
// sum leaves the type (probed on .NET 8 to 11, also for 67 items, where a span would be summed in lanes). Its value is the sum
// Spec.Sum states, and its obligation is a sufficient condition for no partial sum to overflow: each item checked one by one when
// the items are known, and otherwise every item at most int.MaxValue / count in size.

internal sealed partial class CfgSsaLowerer
{
    private static readonly string[] IndexMovingSteps = ["Take", "Skip", "Concat", "Append", "Prepend", "Reverse", "Zip"];

    /// <summary>The steps that give a sequence, not a value, besides Where, Select and GroupBy.</summary>
    private static readonly string[] LazySteps = [.. IndexMovingSteps, "Distinct", .. Bcl.BclTrust.Sorts];

    /// <summary>The type the items of <paramref name="src"/> are known to keep after an Append or Prepend: the added item is proved not null where the item parameter says so.</summary>
    private static ITypeSymbol? KnownTypeAfterAppend(IInvocationOperation inv, SequencePipeline src) =>
        inv.TargetMethod.Parameters[1].Type.NullableAnnotation == NullableAnnotation.NotAnnotated ? src.KnownElemType : null;

    /// <summary>The type the items are known to keep after a Concat: the one both sequences agree on, else none.</summary>
    private static ITypeSymbol? KnownTypeAfterConcat(SequencePipeline first, SequencePipeline second) =>
        SymbolEqualityComparer.IncludeNullability.Equals(first.KnownElemType, second.KnownElemType) ? first.KnownElemType : null;

    /// <summary>The steps of #202 (and Distinct). False when <paramref name="inv"/> is none of them.</summary>
    private bool TryExtractExtendedPipeline(IInvocationOperation inv, string gamma, BlockEnv env, bool emitObligations, int inlineDepth, out SequencePipeline? pipeline)
    {
        pipeline = null;
        var name = inv.TargetMethod.Name;
        if (name is not ("Take" or "Skip" or "Concat" or "Append" or "Prepend" or "Reverse" or "Distinct" or "Zip"))
        {
            return false;
        }

        var parameters = inv.TargetMethod.Parameters;
        if (name is "Take" or "Skip" && (parameters.Length != 2 || parameters[1].Type.SpecialType != SpecialType.System_Int32) ||
            name is "Concat" or "Append" or "Prepend" or "Zip" && parameters.Length != 2 ||
            name is "Reverse" or "Distinct" && parameters.Length != 1)
        {
            throw new ContractLoweringException($"'{inv.Syntax}' is not modelled: only {name} with the arguments the LINQ model takes is.");
        }

        if (!TryExtractPipeline(GetOrderedArgOp(inv, 0), gamma, env, emitObligations, inlineDepth, out var inner))
        {
            return false;
        }

        var src = inner!;
        if (src.HasFilter && IndexMovingSteps.Contains(name))
        {
            throw new ContractLoweringException(
                $"'{inv.Syntax}' is not modelled: {name} after Where or Distinct moves the items to indexes the model does not compute; materialize the filtered items first, or filter after {name}.");
        }

        var count = src.CountTerm;
        switch (name)
        {
            case "Take":
            {
                var n = _translator.IntTermForIndex(LowerExpression(GetOrderedArgOp(inv, 1), gamma, env, emitObligations, inlineDepth));
                pipeline = src with { CountTerm = $"(ite (<= {n} 0) 0 (ite (< {n} {count}) {n} {count}))" };
                return true;
            }

            case "Skip":
            {
                var n = _translator.IntTermForIndex(LowerExpression(GetOrderedArgOp(inv, 1), gamma, env, emitObligations, inlineDepth));
                var skipped = $"(ite (<= {n} 0) 0 (ite (< {n} {count}) {n} {count}))";
                pipeline = src with { CountTerm = $"(- {count} {skipped})", ElementAt = i => src.ElementAt($"(+ {i} {skipped})") };
                return true;
            }

            case "Reverse":
                pipeline = src with { ElementAt = i => src.ElementAt($"(- {count} 1 {i})") };
                return true;

            case "Append" or "Prepend":
            {
                var item = _translator.ConvertTo(LowerExpression(GetOrderedArgOp(inv, 1), gamma, env, emitObligations, inlineDepth), src.CurrentElemType);
                // The item is handed to a TSource, so it is proved not null where that type says so (CheckNonNullHandOff).
                var known = KnownTypeAfterAppend(inv, src);
                pipeline = name == "Append"
                    ? src with { CountTerm = $"(+ {count} 1)", ElementAt = i => Ite($"(< {i} {count})", src.ElementAt(i), item), KnownElemType = known }
                    : src with { CountTerm = $"(+ {count} 1)", ElementAt = i => Ite($"(= {i} 0)", item, src.ElementAt($"(- {i} 1)")), KnownElemType = known };
                return true;
            }

            case "Concat" or "Zip":
            {
                if (!TryExtractPipeline(GetOrderedArgOp(inv, 1), gamma, env, emitObligations, inlineDepth, out var second) || second!.HasFilter)
                {
                    throw new ContractLoweringException($"'{inv.Syntax}' is not modelled: the second sequence must be an immutable sequence or a query over one without Where or Distinct.");
                }

                if (name == "Concat")
                {
                    if (_types.GetSort(second.CurrentElemType) != _types.GetSort(src.CurrentElemType))
                    {
                        throw new ContractLoweringException($"'{inv.Syntax}' is not modelled: the two sequences hold different item types.");
                    }

                    pipeline = src with
                    {
                        KnownElemType = KnownTypeAfterConcat(src, second),
                        CountTerm = $"(+ {count} {second.CountTerm})",
                        ElementAt = i => Ite($"(< {i} {count})", src.ElementAt(i), _translator.ConvertTo(second.ElementAt($"(- {i} {count})"), src.CurrentElemType)),
                    };
                    return true;
                }

                // Zip(second): the pairs (First, Second), as many as the shorter sequence has.
                if (inv.TargetMethod.ReturnType is not INamedTypeSymbol { TypeArguments.Length: 1 } zipped ||
                    zipped.TypeArguments[0] is not INamedTypeSymbol { IsTupleType: true } pairType ||
                    !_types.TryGetComposite(pairType, out var pair) || pair!.Fields.Count != 2)
                {
                    throw new ContractLoweringException($"'{inv.Syntax}' is not modelled: only Zip(second) into pairs is.");
                }

                pipeline = src with
                {
                    CountTerm = $"(ite (< {count} {second.CountTerm}) {count} {second.CountTerm})",
                    CurrentElemType = pairType,
                    KnownElemType = null,
                    ElementAt = i => new SmtTypedTerm(
                        $"({pair.ConstructorName} {_translator.ConvertTo(src.ElementAt(i), pair.Fields[0].Type).Term} {_translator.ConvertTo(second.ElementAt(i), pair.Fields[1].Type).Term})",
                        pairType),
                };
                return true;
            }

            case "Distinct":
            {
                var elemType = src.CurrentElemType;
                ThrowIfItemEqualityUnmodeled(elemType, $"'{inv.Syntax}'", hashed: true); // Distinct finds the items it has kept by their hash codes
                pipeline = src with
                {
                    HasFilter = true,
                    FilterAt = i =>
                    {
                        var j = $"__ver_dst_{++_quantifierCounter}";
                        var earlier = $"(and (>= {j} 0) (< {j} {i}) {src.FilterAt(j)})";
                        return CombineAnd(src.FilterAt(i),
                            $"(forall (({j} Int)) (=> {earlier} (not {EqualityTerm(src.ElementAt(j).Term, src.ElementAt(i).Term, elemType)})))");
                    },
                };
                return true;
            }
        }

        return false;
    }

    private static SmtTypedTerm Ite(string condition, SmtTypedTerm then, SmtTypedTerm otherwise) =>
        new($"(ite {condition} {then.Term} {otherwise.Term})", then.Type);

    /// <summary>The ends of #202: element access, Min, Max and Sum. False when <paramref name="inv"/> is none of them.</summary>
    private bool TryLowerLinqTerminal(IInvocationOperation inv, string gamma, BlockEnv env, bool emitObligations, int inlineDepth, out SmtTypedTerm result)
    {
        result = default!;
        var method = inv.TargetMethod;
        var name = method.Name;
        if (LazySteps.Contains(name, StringComparer.Ordinal))
        {
            ThrowIntermediateLinqOperator(inv);
        }

        var isElement = name is "First" or "Last" or "Single" or "FirstOrDefault" or "LastOrDefault" or "SingleOrDefault";
        var isIndex = name is "ElementAt" or "ElementAtOrDefault";
        var isReduction = name is "Min" or "Max" or "Sum";
        if (!isElement && !isIndex && !isReduction)
        {
            return false;
        }

        var loc = inv.Syntax.GetLocation();
        var what = $"'{inv.Syntax}'";
        var parameters = method.Parameters;
        var hasLambda = parameters.Length == 2 && parameters[1].Type.TypeKind == TypeKind.Delegate;
        if (parameters.Length > 2 || parameters.Length == 2 && !hasLambda && !(isIndex && parameters[1].Type.SpecialType == SpecialType.System_Int32))
        {
            throw new ContractLoweringException($"{what} is not modelled: only {name} with a predicate, a selector or an int index is.");
        }

        if (!TryExtractPipeline(GetOrderedArgOp(inv, 0), gamma, env, emitObligations, inlineDepth, out var source))
        {
            throw new ContractLoweringException($"Unsupported LINQ source in {what}.");
        }

        var pipe = source!;
        var checks = ChecksThrowingOperations(emitObligations);
        var count = pipe.CountTerm;

        if (isIndex)
        {
            if (pipe.HasFilter)
            {
                throw new ContractLoweringException($"{what} is not modelled after Where or Distinct.");
            }

            var idx = _translator.IntTermForIndex(LowerExpression(GetOrderedArgOp(inv, 1), gamma, env, emitObligations, inlineDepth));
            var inRange = $"(and (>= {idx} 0) (< {idx} {count}))";
            if (name == "ElementAt")
            {
                if (checks)
                {
                    EmitSafetyObligation("CollectionBounds", $"Index within the sequence for ElementAt in {what}", loc, gamma, inRange,
                        "ElementAt throws for an index outside the sequence (ArgumentOutOfRangeException, IndexOutOfRangeException for an ImmutableArray).");
                }

                result = Converted(KnownItem(pipe, loc, idx), method.ReturnType);
                return true;
            }

            result = Converted(Ite(inRange, KnownItem(pipe, loc, idx), ZeroValue(pipe.CurrentElemType, what)), method.ReturnType);
            return true;
        }

        if (isReduction && hasLambda)
        {
            // Min(selector), Max(selector), Sum(selector): the selector is a Select step.
            pipe = SelectStep(pipe, GetOrderedArgOp(inv, 1), inv, gamma, env, inlineDepth);
        }

        if (isReduction)
        {
            result = name == "Sum"
                ? LowerLinqSum(pipe, method.ReturnType, what, gamma, loc, checks)
                : LowerLinqExtreme(pipe, name == "Max", method.ReturnType, what, gamma, loc, checks);
            return true;
        }

        // First, Last, Single and their OrDefault forms, with or without a predicate.
        if (hasLambda)
        {
            pipe = WhereStep(pipe, GetOrderedArgOp(inv, 1), inv, gamma, env, inlineDepth);
        }

        var orDefault = name.EndsWith("OrDefault", StringComparison.Ordinal);
        var kind = orDefault ? name.Substring(0, name.Length - "OrDefault".Length) : name;
        var zero = ZeroValue(pipe.CurrentElemType, what);
        if (!pipe.HasFilter)
        {
            var nonEmpty = $"(> {count} 0)";
            switch (kind)
            {
                case "First" or "Last":
                {
                    if (!orDefault && checks)
                    {
                        EmitSafetyObligation("CollectionBounds", $"Sequence not empty for {name} in {what}", loc, gamma, nonEmpty, $"{name} of an empty sequence throws InvalidOperationException.");
                    }

                    var item = KnownItem(pipe, loc, kind == "First" ? "0" : $"(- {count} 1)");
                    result = Converted(orDefault ? Ite(nonEmpty, item, zero) : item, method.ReturnType);
                    return true;
                }

                default:
                {
                    if (checks)
                    {
                        EmitSafetyObligation("CollectionBounds", $"Sequence has {(orDefault ? "at most" : "exactly")} one item for {name} in {what}", loc, gamma,
                            orDefault ? $"(<= {count} 1)" : $"(= {count} 1)", $"{name} throws InvalidOperationException for {(orDefault ? "more than one item" : "no item or more than one")}.");
                    }

                    result = Converted(orDefault ? Ite($"(= {count} 1)", KnownItem(pipe, loc, "0"), zero) : KnownItem(pipe, loc, "0"), method.ReturnType);
                    return true;
                }
            }
        }

        // A filtered query: the first and last indexes that pass the filter, or -1.
        string Match(string i) => CombineAnd($"(and (>= {i} 0) (< {i} {count}))", pipe.FilterAt(i));
        var first = MatchIndex(count, Match, last: false, what, loc);
        if (kind == "First" || kind == "Single")
        {
            if (checks)
            {
                if (kind == "Single")
                {
                    var last = MatchIndex(count, Match, last: true, what, loc);
                    EmitSafetyObligation("CollectionBounds", $"Sequence has {(orDefault ? "at most" : "exactly")} one matching item for {name} in {what}", loc, gamma,
                        orDefault ? $"(= {first} {last})" : $"(and (>= {first} 0) (= {first} {last}))",
                        $"{name} throws InvalidOperationException for {(orDefault ? "more than one item" : "no item or more than one")}.");
                }
                else if (!orDefault)
                {
                    EmitSafetyObligation("CollectionBounds", $"A matching item exists for {name} in {what}", loc, gamma, $"(>= {first} 0)", $"{name} throws InvalidOperationException when no item matches.");
                }
            }

            result = Converted(orDefault ? Ite($"(>= {first} 0)", KnownItem(pipe, loc, first), zero) : KnownItem(pipe, loc, first), method.ReturnType);
            return true;
        }

        var lastIdx = MatchIndex(count, Match, last: true, what, loc);
        if (!orDefault && checks)
        {
            EmitSafetyObligation("CollectionBounds", $"A matching item exists for {name} in {what}", loc, gamma, $"(>= {lastIdx} 0)", $"{name} throws InvalidOperationException when no item matches.");
        }

        result = Converted(orDefault ? Ite($"(>= {lastIdx} 0)", KnownItem(pipe, loc, lastIdx), zero) : KnownItem(pipe, loc, lastIdx), method.ReturnType);
        return true;
    }

    private SmtTypedTerm Converted(SmtTypedTerm value, ITypeSymbol type) =>
        SymbolEqualityComparer.Default.Equals(value.Type, type) ? value : _translator.ConvertTo(value, type);

    /// <summary>A <c>Select</c> step from a selector lambda, as <c>TryExtractPipeline</c> builds one.</summary>
    private SequencePipeline SelectStep(SequencePipeline inner, IOperation lambda, IInvocationOperation inv, string gamma, BlockEnv env, int inlineDepth)
    {
        if (!TryExtractSingleParamLambda(lambda, out var p, out var body))
        {
            throw new ContractLoweringException($"The selector of '{inv.Syntax}' must be a single-expression lambda.");
        }

        var capturedEnv = env.Clone();
        var checkIdx = $"__ver_s_{++_quantifierCounter}";
        var inRange = $"(and (>= {checkIdx} 0) (< {checkIdx} {inner.CountTerm}))";
        var (sample, obs) = LowerLambdaInQuantifier(p!, body!, inner.ElementAt(checkIdx), gamma, capturedEnv, inlineDepth);
        EmitQuantifiedLambdaObligations(checkIdx, CombineAnd(CombineAnd(inRange, inner.FilterAt(checkIdx)), PipelineFactAt(inner, checkIdx)), obs, inv.Syntax.GetLocation(), gamma);
        return inner with
        {
            CurrentElemType = sample.Type,
            KnownElemType = LambdaResultType(body!),
            ElementAt = i => LowerLambdaInQuantifier(p!, body!, inner.ElementAt(i), gamma, capturedEnv, inlineDepth).Result,
        };
    }

    /// <summary>A <c>Where</c> step from a predicate lambda, as <c>TryExtractPipeline</c> builds one.</summary>
    private SequencePipeline WhereStep(SequencePipeline inner, IOperation lambda, IInvocationOperation inv, string gamma, BlockEnv env, int inlineDepth)
    {
        if (!TryExtractSingleParamLambda(lambda, out var p, out var body))
        {
            throw new ContractLoweringException($"The predicate of '{inv.Syntax}' must be a single-expression lambda.");
        }

        var capturedEnv = env.Clone();
        var checkIdx = $"__ver_w_{++_quantifierCounter}";
        var inRange = $"(and (>= {checkIdx} 0) (< {checkIdx} {inner.CountTerm}))";
        var (_, obs) = LowerLambdaInQuantifier(p!, body!, inner.ElementAt(checkIdx), gamma, capturedEnv, inlineDepth);
        EmitQuantifiedLambdaObligations(checkIdx, CombineAnd(CombineAnd(inRange, inner.FilterAt(checkIdx)), PipelineFactAt(inner, checkIdx)), obs, inv.Syntax.GetLocation(), gamma);
        return inner with
        {
            HasFilter = true,
            FilterAt = i => CombineAnd(inner.FilterAt(i), LowerLambdaInQuantifier(p!, body!, inner.ElementAt(i), gamma, capturedEnv, inlineDepth).Result.Term),
        };
    }

    /// <summary>The first (last) index where <paramref name="match"/> holds, or -1: a fresh Int whose definition has one solution.</summary>
    private string MatchIndex(string count, Func<string, string> match, bool last, string what, Location loc)
    {
        if (_inQuantifierDepth > 0 || _inSpecQuantifierDepth > 0 || _assertionBinders.Count > 0)
        {
            throw new ContractLoweringException($"{what} inside a quantified lambda is not modelled; compute it before the query.");
        }

        var r = NewTermName(last ? "lastMatch" : "firstMatch", Origin.Primitive);
        _decls.Add($"(declare-const {r} Int)");
        var i = $"__ver_mi_{++_quantifierCounter}";

        var skipped = last ? $"(or (< {r} 0) (> {i} {r}))" : $"(or (< {r} 0) (< {i} {r}))";
        AssumeModelled(
            $"(and (>= {r} -1) (or (= {r} -1) (< {r} {count})) (=> (>= {r} 0) {match(r)}) (forall (({i} Int)) (=> (and {skipped} (>= {i} 0) (< {i} {count})) (not {match(i)}))))",
            PremiseKind.CollectionAxiom, last ? "the last matching item, or -1" : "the first matching item, or -1", loc);
        return r;
    }

    /// <summary>
    /// <c>Min()</c> or <c>Max()</c>: the least (greatest) item that passes the filter, of a type with an exact default order. An empty
    /// sequence throws InvalidOperationException (a nullable item type, which returns null instead, is refused).
    /// </summary>
    private SmtTypedTerm LowerLinqExtreme(SequencePipeline pipe, bool max, ITypeSymbol resultType, string what, string gamma, Location loc, bool checks)
    {
        var elemType = pipe.CurrentElemType;
        if (!HasExactDefaultOrder(elemType) || elemType.SpecialType == SpecialType.System_Boolean)
        {
            throw new ContractLoweringException(
                $"{what} is not modelled: {(max ? "Max" : "Min")} is modelled over the integer types, char and enums, whose order the model holds exactly, not over '{elemType.ToDisplayString()}'.");
        }

        if (_inQuantifierDepth > 0 || _inSpecQuantifierDepth > 0 || _assertionBinders.Count > 0)
        {
            throw new ContractLoweringException($"{what} inside a quantified lambda is not modelled; compute it before the query.");
        }

        var count = pipe.CountTerm;
        string Match(string i) => CombineAnd($"(and (>= {i} 0) (< {i} {count}))", pipe.FilterAt(i));
        var i = $"__ver_mx_{++_quantifierCounter}";
        var any = $"(exists (({i} Int)) {Match(i)})";
        if (checks)
        {
            EmitSafetyObligation("CollectionBounds", $"Sequence not empty for {(max ? "Max" : "Min")} in {what}", loc, gamma,
                pipe.HasFilter ? any : $"(> {count} 0)", $"{(max ? "Max" : "Min")} of an empty sequence throws InvalidOperationException.");
        }

        // The index of an extreme item: among finitely many indexes one always exists when any passes the filter.
        var r = NewTermName(max ? "argMax" : "argMin", Origin.Primitive);
        _decls.Add($"(declare-const {r} Int)");
        var at = pipe.ElementAt(r).Term;
        var other = pipe.ElementAt(i).Term;
        var before = max ? OrderLessOrEqual(other, at, elemType) : OrderLessOrEqual(at, other, elemType);
        AssumeModelled($"(=> {any} (and {Match(r)} (forall (({i} Int)) (=> {Match(i)} {before}))))",
            PremiseKind.CollectionAxiom, max ? "Max: the greatest item" : "Min: the least item", loc);
        return Converted(pipe.ElementAt(r), resultType);
    }

    /// <summary>
    /// <c>Sum()</c> over <c>int</c> or <c>long</c>: the sum Spec.Sum states (the same function for the same items), and the obligation
    /// that no partial sum, added in order with checked arithmetic, leaves the type.
    /// </summary>
    private SmtTypedTerm LowerLinqSum(SequencePipeline pipe, ITypeSymbol resultType, string what, string gamma, Location loc, bool checks)
    {
        if (resultType.SpecialType is not (SpecialType.System_Int32 or SpecialType.System_Int64) ||
            pipe.CurrentElemType.SpecialType != resultType.SpecialType)
        {
            throw new ContractLoweringException($"{what} is not modelled: Sum is modelled over int and long (a decimal sum rounds, a double sum is inexact).");
        }

        if (_inQuantifierDepth > 0 || _inSpecQuantifierDepth > 0 || _assertionBinders.Count > 0)
        {
            throw new ContractLoweringException($"{what} inside a quantified lambda is not modelled; compute it before the query.");
        }

        var intType = _compilation.GetSpecialType(SpecialType.System_Int32);
        var width = resultType.SpecialType == SpecialType.System_Int32 ? 32 : 64;
        var maxValue = width == 32 ? int.MaxValue.ToString(CultureInfo.InvariantCulture) : long.MaxValue.ToString(CultureInfo.InvariantCulture);
        var minValue = width == 32 ? int.MinValue.ToString(CultureInfo.InvariantCulture) : long.MinValue.ToString(CultureInfo.InvariantCulture);
        string Exact(SmtTypedTerm item) => _translator.IntTermForIndex(item);
        string Fits(string exact) => $"(and (<= {minValue} {exact}) (<= {exact} {maxValue}))";
        var valueSort = _types.GetSort(resultType);
        var isBv = ContractExpressionTranslator.IsBitVecSort(valueSort);

        // Known items, few of them: each partial sum, exactly.
        if (_knownConcreteSequences.TryGetValue(pipe.BaseSeq.Term, out var known) && known.Count <= 16 &&
            pipe.CountTerm == $"(seq_count_{pipe.SeqId} {pipe.BaseSeq.Term})")
        {
            var partial = "0";
            var fits = new List<string>();
            for (var k = 0; k < known.Count; k++)
            {
                var idx = k.ToString(CultureInfo.InvariantCulture);
                partial = $"(+ {partial} (ite {pipe.FilterAt(idx)} {Exact(pipe.ElementAt(idx))} 0))";
                fits.Add(Fits(partial));
            }

            if (checks && fits.Count > 0)
            {
                EmitSafetyObligation("Overflow", $"Each partial sum of {what} fits ({(width == 32 ? "int" : "long")}; Sum throws OverflowException otherwise)", loc, gamma,
                    fits.Count == 1 ? fits[0] : $"(and {string.Join(" ", fits)})");
            }

            return new SmtTypedTerm(isBv ? $"((_ int2bv {width}) {partial})" : partial, resultType);
        }

        // Any other sequence: the sum function of Spec.Sum over the same item term.
        var idxVar = $"__ver_sk_{_specSumDepth}";
        var idxSort = isBv ? "(_ BitVec 32)" : "Int";
        var idxAsInt = isBv ? _translator.IntTermForIndex(new SmtTypedTerm(idxVar, intType)) : idxVar;
        var item = pipe.ElementAt(idxAsInt);
        var term = pipe.HasFilter ? $"(ite {pipe.FilterAt(idxAsInt)} {item.Term} {_types.GetDefaultTerm(resultType)})" : item.Term;
        var startArg = isBv ? "(_ bv0 32)" : "0";
        var endArg = isBv ? SizeAsInt(pipe.CountTerm).Term : pipe.CountTerm;
        var valueFn = SumFunction(valueSort, term, idxVar, idxSort, Array.Empty<SumParam>(), roundedDecimal: false);
        var previousEnd = isBv ? $"(bvsub {endArg} (_ bv1 32))" : $"(- {endArg} 1)";
        EmitSumUnfolding(valueFn, startArg, endArg, "", loc);
        EmitSumCongruence(valueFn, startArg, endArg, "", loc);
        EmitSumCongruence(valueFn, startArg, previousEnd, "", loc);
        EmitSumOfSorted(valueFn, startArg, endArg, loc);

        if (checks)
        {
            // Every item at most MaxValue / count in size: then every partial sum of at most count items fits.
            var n = pipe.CountTerm;
            var j = $"__ver_sb_{++_quantifierCounter}";
            var bound = $"(div {maxValue} {n})";
            var jItem = Exact(pipe.ElementAt(j));
            var small = $"(forall (({j} Int)) (=> {CombineAnd($"(and (>= {j} 0) (< {j} {n}))", pipe.FilterAt(j))} (and (<= (- {bound}) {jItem}) (<= {jItem} {bound}))))";
            EmitSafetyObligation("Overflow", $"Each partial sum of {what} fits ({(width == 32 ? "int" : "long")}; Sum throws OverflowException otherwise)", loc, gamma,
                $"(or (<= {n} 0) {small})",
                $"Sum adds the items in order with checked arithmetic. The prover checks that every item is at most {(width == 32 ? "int" : "long")}.MaxValue / Count in size, which keeps every partial sum in range.");
        }

        return new SmtTypedTerm($"({valueFn} {startArg} {endArg})", resultType);
    }
}
