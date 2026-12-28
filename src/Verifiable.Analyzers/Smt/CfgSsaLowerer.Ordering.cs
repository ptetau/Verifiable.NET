using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

// Sorting (decision 0017): OrderBy, OrderByDescending, ThenBy, ThenByDescending, Order and OrderDescending.
//
// A sort is a new place for each item: a function from the places of the result to the places of the source that pass the
// filter, with its inverse, so nothing is lost, added or doubled. Of two items, the one with the lesser key comes first, and
// two with equal keys keep the order they had (LINQ's sort is stable). Exactly one such function exists for any finite
// sequence and any total order, so stating it never contradicts anything.

internal sealed partial class CfgSsaLowerer
{
    /// <summary>One key of a sort: what it reads of the item at an index, its type, and whether the greater comes first.</summary>
    private sealed record SortKey(Func<string, SmtTypedTerm> At, ITypeSymbol Type, bool Descending);

    /// <summary>The function each sort was given, by what it sorts and how, so that the same sort written twice is one sort.</summary>
    private readonly Dictionary<string, string> _sorts = [with(StringComparer.Ordinal)];

    private static readonly string[] SortedByTheirOperators =
        ["System.DateOnly", "System.TimeOnly", "System.TimeSpan", "System.DateTimeOffset", "System.Int128", "System.UInt128"];

    private static bool IsSort(string name) => Bcl.BclTrust.Sorts.Contains(name, StringComparer.Ordinal);

    /// <summary>A sort, or else one of the other steps of a query.</summary>
    private bool TryExtractSort(IInvocationOperation inv, string gamma, BlockEnv env, bool emitObligations, int inlineDepth, out SequencePipeline? pipeline)
    {
        pipeline = IsSort(inv.TargetMethod.Name) ? SortStep(inv, gamma, env, emitObligations, inlineDepth) : null;
        return pipeline is not null || TryExtractExtendedPipeline(inv, gamma, env, emitObligations, inlineDepth, out pipeline);
    }

    private SequencePipeline SortStep(IInvocationOperation inv, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        // ThenBy adds a key to the sort it is called on: all of them make one sort, the first written first.
        var calls = new List<IInvocationOperation> { inv };
        while (calls[0].TargetMethod.Name is "ThenBy" or "ThenByDescending")
        {
            calls.Insert(0, SkipSequenceConversions(GetOrderedArgOp(calls[0], 0)) is IInvocationOperation before && IsLinqOperatorCall(before) && IsSort(before.TargetMethod.Name)
                ? before
                : throw new ContractLoweringException($"'{inv.Syntax}' is not modelled: {calls[0].TargetMethod.Name} must be called on the OrderBy itself."));
        }

        if (_inQuantifierDepth > 0 || _inSpecQuantifierDepth > 0 || _assertionBinders.Count > 0)
        {
            throw new ContractLoweringException($"'{inv.Syntax}' inside a quantified lambda is not modelled; sort before the query.");
        }

        if (!TryExtractPipeline(GetOrderedArgOp(calls[0], 0), gamma, env, emitObligations, inlineDepth, out var extracted))
        {
            throw new ContractLoweringException($"Unsupported LINQ source in '{inv.Syntax}'.");
        }

        var source = extracted!;
        var keys = calls.Select(call => KeyOf(call, source, gamma, env, inlineDepth)).ToList();
        var loc = inv.Syntax.GetLocation();
        var count = source.HasFilter ? FilteredCount(source, loc) : source.CountTerm;
        var place = SortedPlaces(source, count, keys, loc);
        return source with
        {
            CountTerm = count,
            ElementAt = i => source.ElementAt(SmtPrinter.Print(PlaceAt(place, IntVar(i)))),
            FilterAt = _ => "true",
            HasFilter = false,
        };
    }

    private SortKey KeyOf(IInvocationOperation call, SequencePipeline source, string gamma, BlockEnv env, int inlineDepth)
    {
        var descending = call.TargetMethod.Name.EndsWith("Descending", StringComparison.Ordinal);
        var last = call.TargetMethod.Parameters.Length - 1;
        var ordinal = string.Equals(call.TargetMethod.Parameters[last].Type.Name, "IComparer", StringComparison.Ordinal);
        if (ordinal && !Bcl.BclTrust.IsOrdinalComparer(GetOrderedArgOp(call, last)))
        {
            throw new ContractLoweringException($"'{call.Syntax}' is not modelled: the only comparer a sort may use is StringComparer.Ordinal.");
        }

        var keys = call.TargetMethod.Name is "Order" or "OrderDescending" ? source : SelectStep(source, GetOrderedArgOp(call, 1), call, gamma, env, inlineDepth);
        var type = keys.CurrentElemType;
        var known = ordinal ? type.SpecialType == SpecialType.System_String : HasExactDefaultOrder(type) || IsOrderedByItsOperators(type);
        if (!known)
        {
            throw new ContractLoweringException(type.SpecialType == SpecialType.System_String
                ? $"'{call.Syntax}' is not modelled: text sorts by the language of the machine it runs on. Pass StringComparer.Ordinal."
                : $"'{call.Syntax}' is not modelled: a sort key must be a whole number, a decimal, a date, a time, a char, a bool, an enum, or text with StringComparer.Ordinal, not '{type.ToDisplayString()}'.");
        }

        return new SortKey(keys.ElementAt, type, descending);
    }

    /// <summary>A type whose default comparer agrees with its <c>&lt;</c> for every pair of values (not a floating-point one: NaN).</summary>
    private static bool IsOrderedByItsOperators(ITypeSymbol type) =>
        type.SpecialType is SpecialType.System_Decimal or SpecialType.System_DateTime ||
        SortedByTheirOperators.Contains(Verifiable.Shared.CheckedCodeRules.FrameworkName(type), StringComparer.Ordinal);

    /// <summary>Whether the key at <paramref name="one"/> goes strictly before the one at <paramref name="other"/>.</summary>
    private SmtTerm KeyBefore(SortKey key, string one, string other, Location loc)
    {
        var (a, b) = key.Descending ? (key.At(other), key.At(one)) : (key.At(one), key.At(other));
        if (HasExactDefaultOrder(key.Type))
        {
            return SmtTerm.Terms.Not(SmtTerm.Raw(OrderLessOrEqual(b.Term, a.Term, key.Type), SmtSort.Bool));
        }

        if (key.Type.SpecialType == SpecialType.System_String)
        {
            return SmtTerm.Raw(OrdinalLess(a.Term, b.Term), SmtSort.Bool);
        }

        _inQuantifierDepth++;
        try
        {
            var less = LowerBinaryOperator(BinaryOperatorKind.LessThan, a, b, _compilation.GetSpecialType(SpecialType.System_Boolean), "true", loc, emitObligations: false);
            return SmtTerm.Raw(less.Term, SmtSort.Bool);
        }
        finally
        {
            _inQuantifierDepth--;
        }
    }

    /// <summary>Whether the item at <paramref name="left"/> goes before the one at <paramref name="right"/>: by the first key that tells them apart, else as they were.</summary>
    private SmtTerm ItemBefore(IReadOnlyList<SortKey> keys, string left, string right, Location loc) =>
        keys.Reverse().Aggregate(
            SmtTerm.Terms.Lt(IntVar(left), IntVar(right)),
            (later, key) => SmtTerm.Terms.Or(
                KeyBefore(key, left, right, loc),
                SmtTerm.Terms.And(SmtTerm.Terms.Not(KeyBefore(key, right, left, loc)), later)));

    /// <summary>The function from each place of the sorted result to the place its item had, with what is known of it.</summary>
    private string SortedPlaces(SequencePipeline source, string count, IReadOnlyList<SortKey> keys, Location loc)
    {
        const string first = "__ver_ord_a";
        const string second = "__ver_ord_b";
        var before = ItemBefore(keys, first, second, loc);
        var sorted = $"{source.BaseSeq.Term}|{source.CountTerm}|{source.FilterAt(first)}|{SmtPrinter.Print(before)}";
        if (_sorts.TryGetValue(sorted, out var known)) return known;

        var place = NewTermName("sortedFrom", Origin.Primitive);
        var inverse = NewTermName("sortedTo", Origin.Primitive);
        _sorts[sorted] = place;
        _decls.Add(SmtPrinter.Print(SmtTerm.Terms.DeclareFun(place, ["Int"], "Int")));
        _decls.Add(SmtPrinter.Print(SmtTerm.Terms.DeclareFun(inverse, ["Int"], "Int")));

        var (a, b) = (IntVar(first), IntVar(second));
        SmtTerm InResult(SmtTerm i) => Within(i, count);
        SmtTerm InSource(SmtTerm i) => SmtTerm.Terms.And(Within(i, source.CountTerm), SmtTerm.Raw(source.FilterAt(SmtPrinter.Print(i)), SmtSort.Bool));
        void State(SmtTerm fact, string trigger, string what, params string[] over) => AssumeModelled(
            SmtPrinter.Print(SmtTerm.Terms.Forall(over.Select(name => (name, "Int")), SmtTerm.Terms.Pattern(fact, trigger))), PremiseKind.CollectionAxiom, what, loc);

        State(SmtTerm.Terms.Implies(InResult(a), SmtTerm.Terms.And(InSource(PlaceAt(place, a)), SmtTerm.Terms.Eq(PlaceAt(inverse, PlaceAt(place, a)), a))),
            $"{place} {first}", "every item of a sorted sequence comes from its own place in the source", first);
        // Asked of a place in the result, and of any item read from the source.
        foreach (var trigger in new[] { $"{inverse} {first}", $"select {ItemArray(source.SeqId, source.BaseSeq.Term)} {first}" })
        {
            State(SmtTerm.Terms.Implies(InSource(a), SmtTerm.Terms.And(InResult(PlaceAt(inverse, a)), SmtTerm.Terms.Eq(PlaceAt(place, PlaceAt(inverse, a)), a))),
                trigger, "every item of the source is in the sorted sequence", first);
        }

        AssumeModelled(
            SmtPrinter.Print(SmtTerm.Terms.Forall([(first, "Int"), (second, "Int")], SmtTerm.Terms.Implies(
                SmtTerm.Terms.And(InResult(a), InResult(b), SmtTerm.Terms.Lt(a, b)),
                ItemBefore(keys, SmtPrinter.Print(PlaceAt(place, a)), SmtPrinter.Print(PlaceAt(place, b)), loc)))),
            PremiseKind.CollectionAxiom, "a sorted sequence is in order", loc);
        return place;
    }

    /// <summary>Each list made by sorting another and nothing else, by its term: how its items are read, how the other's are, and its length.</summary>
    private readonly Dictionary<string, (string Item, string SourceItem, string Count)> _sortedLists = [with(StringComparer.Ordinal)];

    private void RememberSorted(IOperation query, SequencePipeline sorted, SmtTypedTerm made, int id)
    {
        var from = SkipSequenceConversions(query);
        if (from is not IInvocationOperation { TargetMethod.Name: { } name } || !IsLinqOperatorCall(from) || !IsSort(name)) return;
        while (from is IInvocationOperation call && IsLinqOperatorCall(from) && IsSort(call.TargetMethod.Name)) from = SkipSequenceConversions(GetOrderedArgOp(call, 0));
        if (IsLinqOperatorCall(from)) return;

        _sortedLists[made.Term] = (ItemArray(id, made.Term), ItemArray(sorted.SeqId, sorted.BaseSeq.Term), Applied(FormattableString.Invariant($"seq_count_{id}"), made.Term));
    }

    private static string ItemArray(int id, string sequence) => Applied(FormattableString.Invariant($"seq_elems_{id}"), sequence);

    /// <summary>
    /// A sum over the whole of a sorted list is the same sum over the list it was sorted from: the same terms in another
    /// order. Stated only for a sum that adds exactly, and whose term uses its index only to read an item of the sorted list, and that list in no other way.
    /// </summary>
    private void EmitSumOfSorted(string function, string start, string end, Location loc)
    {
        var sum = _sumFunctions.Values.First(f => string.Equals(f.Name, function, StringComparison.Ordinal));
        var addsExactly = sum.Countdown is not null && !sum.BvIndex;
        var readsNoOtherVariable = sum.ParamNames.Length == 0 && !HasBinder(sum.Term) && !BoundNameToken.IsMatch(start + " " + end);
        if (!addsExactly || !readsNoOtherVariable) return;

        var kind = sum.Kind.Split('|');
        foreach (var sorted in _sortedLists.ToList())
        {
            string Read(string items) => SmtPrinter.Print(SmtTerm.Terms.Call("select", SmtSort.Int, SmtTerm.Raw(items, SmtSort.Int), IntVar(kind[2])));
            var rest = sum.Term.Replace(Read(sorted.Value.Item), string.Empty);
            if (rest.Length == sum.Term.Length || rest.Split('(', ')', ' ').Any(word => string.Equals(word, sorted.Key, StringComparison.Ordinal) || string.Equals(word, kind[2], StringComparison.Ordinal))) continue;

            var before = SumFunction(kind[0], sum.Term.Replace(Read(sorted.Value.Item), Read(sorted.Value.SourceItem)), kind[2], kind[1], Array.Empty<SumParam>(), roundedDecimal: false);
            SmtTerm Of(string f) => SmtTerm.Terms.Call(f, SmtSort.Real, IntVar(start), IntVar(end));
            AssumeModelled(
                SmtPrinter.Print(SmtTerm.Terms.Implies(
                    SmtTerm.Terms.And(SmtTerm.Terms.Eq(IntVar(start), SmtTerm.Terms.IntLit(0)), SmtTerm.Terms.Eq(IntVar(end), IntVar(sorted.Value.Count))),
                    SmtTerm.Terms.Eq(Of(function), Of(before)))),
                PremiseKind.SumCongruence, "a sum over a sorted list is the sum over the list it was sorted from", loc);
        }
    }

    private static SmtTerm IntVar(string text) => SmtTerm.Raw(text, SmtSort.Int);

    private static SmtTerm PlaceAt(string function, SmtTerm index) => SmtTerm.Terms.Call(function, SmtSort.Int, index);

    private static SmtTerm Within(SmtTerm index, string count) =>
        SmtTerm.Terms.And(SmtTerm.Terms.Ge(index, SmtTerm.Terms.IntLit(0)), SmtTerm.Terms.Lt(index, IntVar(count)));
}
