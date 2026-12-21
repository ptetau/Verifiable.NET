using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Bcl;

namespace Verifiable.Analyzers.Smt;

// The set algebra of ImmutableHashSet<T> and the bulk updates of ImmutableDictionary<TKey, TValue> (#202, part 2): Union,
// Intersect, Except, SymmetricExcept, IsSubsetOf, IsSupersetOf, IsProperSubsetOf, IsProperSupersetOf, Overlaps, SetEquals, and
// SetItems, RemoveRange. A set or a map is an SMT array of membership (keys compared as the default comparer compares them, see
// KeyEqualityReason), so the members are formulas over that array. The other set of the set algebra must be an ImmutableHashSet<T>,
// the items of SetItems an ImmutableDictionary<TKey, TValue>, and the keys of RemoveRange an ImmutableHashSet, ImmutableArray or
// ImmutableList; any other argument is refused (VER101).
//
// A count of a set the algebra builds is not a function of the two counts. Where it is known (one set inside the other, the two
// disjoint or equal) it is stated; elsewhere it is a fresh value. Each count is an if-then-else, never an assumed fact, so it has a
// value for any two sets the solver picks, also ones whose counts do not match their members (a state no program reaches).

internal sealed partial class CfgSsaLowerer
{
    internal bool LowerImmutableSetAlgebraMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.ImmutableSetAlgebra);
        result = default!;
        var inv = site.Invocation!;
        if (inv.Instance is null || inv.TargetMethod.Parameters.Length != 1)
        {
            return false;
        }

        var gamma = site.Gamma;
        var env = site.Env!;
        var emit = site.EmitObligations;
        var depth = site.InlineDepth;
        var what = $"'{inv.Syntax}'";
        var recv = LowerExpression(inv.Instance, gamma, env, emit, depth);
        CheckReceiverNotNull(recv, inv.Instance, inv.Syntax, "Call", gamma, emit);
        var argOp = SkipSequenceConversions(GetOrderedArgOp(inv, 0));
        var arg = LowerExpression(argOp, gamma, env, emit, depth);
        // Every one of these members throws ArgumentNullException for a null argument.
        CheckSourceNotNull(argOp, arg, gamma, what, emit);

        if (_types.TryGetSetInfo(recv.Type, out var setSort, out var setId, out var elemType))
        {
            ThrowIfKeyEqualityUnmodeled(elemType!, what, collection: recv.Type);
            if (!_types.TryGetSetInfo(arg.Type, out _, out var otherId, out var otherElem) || _types.GetSort(otherElem!) != _types.GetSort(elemType!))
            {
                throw new ContractLoweringException($"{what} is not modelled: the other set must be an ImmutableHashSet<{elemType!.ToDisplayString()}>.");
            }

            // #267: the receiver compares items with its comparer, and the other set's members are what it holds under its own.
            RequireDefaultComparers(recv, what, site.Location, gamma, emit);
            RequireDefaultComparers(arg, what, argOp.Syntax.GetLocation(), gamma, emit);
            result = LowerSetAlgebra(inv.TargetMethod.Name, recv, setSort, setId, elemType!, $"(set_has_{otherId} {arg.Term})", $"(set_count_{otherId} {arg.Term})", what);
            return true;
        }

        if (_types.TryGetDictionaryInfo(recv.Type, out var mapSort, out var dictId, out var kType, out _))
        {
            ThrowIfKeyEqualityUnmodeled(kType!, what, collection: recv.Type);
            // #267: the keys are compared with the receiver's comparer, and SetItems compares old values with new ones.
            RequireDefaultComparers(recv, what, site.Location, gamma, emit, values: string.Equals(inv.TargetMethod.Name, "SetItems", StringComparison.Ordinal));
            result = LowerDictionaryBulkUpdate(inv.TargetMethod.Name, recv, mapSort, dictId, kType!, arg, argOp, gamma, emit, what);
            return true;
        }

        return false;
    }

    private SmtTypedTerm LowerSetAlgebra(string member, SmtTypedTerm recv, string setSort, int setId, ITypeSymbol elemType, string otherHas, string otherCount, string what)
    {
        var eSort = _types.GetSort(elemType);
        var has = $"(set_has_{setId} {recv.Term})";
        var count = $"(set_count_{setId} {recv.Term})";
        var x = $"__ver_set_{++_quantifierCounter}";
        string In(string set) => $"(select {set} {x})";
        string All(string body) => $"(forall (({x} {eSort})) {body})";
        string Some(string body) => $"(exists (({x} {eSort})) {body})";
        var subset = All($"(=> {In(has)} {In(otherHas)})");
        var superset = All($"(=> {In(otherHas)} {In(has)})");
        var disjoint = All($"(not (and {In(has)} {In(otherHas)}))");
        var same = All($"(= {In(has)} {In(otherHas)})");
        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);

        SmtTypedTerm Built(string prefix, string body, string newCount) =>
            BindSsaValue(prefix, new SmtTypedTerm($"(mk-{setSort} (lambda (({x} {eSort})) {body}) {newCount} {NewCollectionIdentity()} {ComparerFields(recv)})", recv.Type));

        switch (member)
        {
            case "Union":
                return Built("setUnion", $"(or {In(has)} {In(otherHas)})",
                    $"(ite {superset} {count} (ite {subset} {otherCount} (ite {disjoint} (+ {count} {otherCount}) {FreshCount("union", what)})))");
            case "Intersect":
                return Built("setIntersect", $"(and {In(has)} {In(otherHas)})",
                    $"(ite {subset} {count} (ite {superset} {otherCount} (ite {disjoint} 0 {FreshCount("intersect", what)})))");
            case "Except":
                return Built("setExcept", $"(and {In(has)} (not {In(otherHas)}))",
                    $"(ite {disjoint} {count} (ite {subset} 0 {FreshCount("except", what)}))");
            case "SymmetricExcept":
                return Built("setSymmetricExcept", $"(not (= {In(has)} {In(otherHas)}))",
                    $"(ite {disjoint} (+ {count} {otherCount}) (ite {same} 0 {FreshCount("symmetricExcept", what)}))");
            case "IsSubsetOf":
                return new SmtTypedTerm(subset, boolType);
            case "IsSupersetOf":
                return new SmtTypedTerm(superset, boolType);
            case "IsProperSubsetOf":
                return new SmtTypedTerm($"(and {subset} {Some($"(and {In(otherHas)} (not {In(has)}))")})", boolType);
            case "IsProperSupersetOf":
                return new SmtTypedTerm($"(and {superset} {Some($"(and {In(has)} (not {In(otherHas)}))")})", boolType);
            case "Overlaps":
                return new SmtTypedTerm(Some($"(and {In(has)} {In(otherHas)})"), boolType);
            case "SetEquals":
                return new SmtTypedTerm(same, boolType);
        }

        throw new ContractLoweringException($"{what} is not modelled.");
    }

    /// <summary>
    /// <c>SetItems(items)</c> with the items of an <c>ImmutableDictionary</c> (each key set to its value there), and <c>RemoveRange(keys)</c>
    /// with the keys of an <c>ImmutableHashSet</c>, <c>ImmutableArray</c> or <c>ImmutableList</c> (a key that is not there, null included, is
    /// skipped).
    /// </summary>
    private SmtTypedTerm LowerDictionaryBulkUpdate(string member, SmtTypedTerm recv, string mapSort, int dictId, ITypeSymbol kType, SmtTypedTerm arg,
        IOperation argOp, string gamma, bool emit, string what)
    {
        var kSort = _types.GetSort(kType);
        var data = $"(map_data_{dictId} {recv.Term})";
        var has = $"(map_has_{dictId} {recv.Term})";
        var count = $"(map_count_{dictId} {recv.Term})";
        var k = $"__ver_key_{++_quantifierCounter}";
        string In(string map) => $"(select {map} {k})";
        string All(string body) => $"(forall (({k} {kSort})) {body})";

        if (member == "SetItems")
        {
            if (!_types.TryGetDictionaryInfo(arg.Type, out _, out var otherId, out var otherK, out var otherV) ||
                _types.GetSort(otherK!) != kSort || !_types.TryGetDictionaryInfo(recv.Type, out _, out _, out _, out var vType) ||
                _types.GetSort(otherV!) != _types.GetSort(vType!))
            {
                throw new ContractLoweringException($"{what} is not modelled: the items must be an ImmutableDictionary of the same key and value types.");
            }

            // #267: the items are the other dictionary's entries as it holds them under its own key comparer.
            RequireDefaultComparers(arg, what, argOp.Syntax.GetLocation(), gamma, emit);
            var otherHas = $"(map_has_{otherId} {arg.Term})";
            var otherCount = $"(map_count_{otherId} {arg.Term})";
            // A key that is there with a value equal to the new one keeps the old value, as SetItem does.
            var keep = FormattableString.Invariant($"ssa_{++_ssaCounter}_keep");
            var kept = SetItemValue(In(has), In(data), FormattableString.Invariant($"(select (map_data_{otherId} {arg.Term}) {k})"), vType!, () =>
            {
                _decls.Add($"(declare-const {keep} (Array {kSort} Bool))");
                return In(keep);
            });
            var newData = $"(lambda (({k} {kSort})) (ite {In(otherHas)} {kept} {In(data)}))";
            var newHas = $"(lambda (({k} {kSort})) (or {In(has)} {In(otherHas)}))";
            var newCount = $"(ite {All($"(=> {In(otherHas)} {In(has)})")} {count} (ite {All($"(not (and {In(has)} {In(otherHas)}))")} (+ {count} {otherCount}) {FreshCount("setItems", what)}))";
            return BindSsaValue("dictSetItems", new SmtTypedTerm($"(mk-{mapSort} {newData} {newHas} {newCount} {NewCollectionIdentity()} {ComparerFields(recv)})", recv.Type));
        }

        if (member == "RemoveRange")
        {
            string removed;
            if (_types.TryGetSetInfo(arg.Type, out _, out var setId, out var setElem) && _types.GetSort(setElem!) == kSort)
            {
                // #267: the keys are the members of the set as it holds them under its own comparer.
                RequireDefaultComparers(arg, what, argOp.Syntax.GetLocation(), gamma, emit);
                removed = $"(select (set_has_{setId} {arg.Term}) {k})";
            }
            else if (_types.TryGetSequenceInfo(arg.Type, out _, out var seqId, out var seqElem, out _) && _types.GetSort(seqElem!) == kSort)
            {
                // A default array as the keys throws (InvalidOperationException), like any default array read as a sequence.
                if (ChecksThrowingOperations(emit))
                {
                    EmitImmutableArrayNonDefaultObligation(arg, $"ImmutableArray must not be default when it is read as a sequence in {what}", argOp.Syntax.GetLocation(), gamma);
                }

                var i = $"__ver_rr_{++_quantifierCounter}";
                removed = $"(exists (({i} Int)) (and (>= {i} 0) (< {i} (seq_count_{seqId} {arg.Term})) (= (select (seq_elems_{seqId} {arg.Term}) {i}) {k})))";
            }
            else
            {
                throw new ContractLoweringException($"{what} is not modelled: the keys must be an ImmutableHashSet, ImmutableArray or ImmutableList of the key type.");
            }

            var newHas = $"(lambda (({k} {kSort})) (and {In(has)} (not {removed})))";
            string newCount;
            if (_knownConcreteSequences.TryGetValue(arg.Term, out var keys) && keys.Count <= 16)
            {
                // The keys are known one by one: each that is there, and not the same as an earlier one, is one entry fewer.
                var gone = new List<string>();
                for (var i = 0; i < keys.Count; i++)
                {
                    var key = _translator.ConvertTo(keys[i], kType).Term;
                    var first = string.Concat(Enumerable.Range(0, i).Select(j => $" (not (= {_translator.ConvertTo(keys[j], kType).Term} {key}))"));
                    gone.Add($"(ite (and (select {has} {key}){first}) 1 0)");
                }

                newCount = gone.Count == 0 ? count : $"(- {count} {string.Join(" ", gone.Count == 1 ? gone : new List<string> { $"(+ {string.Join(" ", gone)})" })})";
            }
            else
            {
                newCount = $"(ite {All($"(=> {In(has)} (not {removed}))")} {count} (ite {All($"(=> {In(has)} {removed})")} 0 {FreshCount("removeRange", what)}))";
            }

            return BindSsaValue("dictRemoveRange", new SmtTypedTerm($"(mk-{mapSort} {data} {newHas} {newCount} {NewCollectionIdentity()} {ComparerFields(recv)})", recv.Type));
        }

        throw new ContractLoweringException($"{what} is not modelled.");
    }

    /// <summary>A count the model does not compute: a fresh value that is not negative.</summary>
    private string FreshCount(string prefix, string what)
    {
        if (_inQuantifierDepth > 0 || _assertionBinders.Count > 0)
        {
            throw new ContractLoweringException($"{what} inside a quantified lambda is not modelled; compute it before the query.");
        }

        var name = $"ssa_{++_ssaCounter}_{prefix}_count";
        _decls.Add($"(declare-const {name} Int)");
        AssumeDomain($"(>= {name} 0)", PremiseKind.CollectionAxiom, $"{prefix}: a count is not negative", Location.None);
        return name;
    }
}
