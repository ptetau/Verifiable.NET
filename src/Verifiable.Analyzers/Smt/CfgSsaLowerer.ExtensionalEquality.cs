using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers.Smt;

// Extensional equality of two immutable collections, for the one-answer check only (#202, part 5). In code, == on an immutable
// collection compares references (refused, or the identity the model gives each collection). Whether a contract fixes one
// answer is about what the answer holds: two lists with the same items in the same order are the same answer, two maps with
// the same keys and values, two sets with the same members.

internal sealed partial class CfgSsaLowerer
{
    private readonly bool _extensionalCollectionEquality;

    /// <summary>The formula that two values of one immutable collection type hold the same items, or false when the type is none.</summary>
    private bool TryExtensionalCollectionEquality(SmtTypedTerm l, SmtTypedTerm r, ITypeSymbol? lType, ITypeSymbol? rType, out string same)
    {
        same = "";
        if (lType is null || rType is null || !SymbolEqualityComparer.Default.Equals(lType, rType))
        {
            return false;
        }

        var i = $"__ver_xeq_{++_quantifierCounter}";
        if (_types.TryGetSequenceInfo(lType, out _, out var seqId, out var elemType, out var isImmArr))
        {
            var items = $"(and (= (seq_count_{seqId} {l.Term}) (seq_count_{seqId} {r.Term})) " +
                        $"(forall (({i} Int)) (=> (and (>= {i} 0) (< {i} (seq_count_{seqId} {l.Term}))) " +
                        $"{EqualityTerm($"(select (seq_elems_{seqId} {l.Term}) {i})", $"(select (seq_elems_{seqId} {r.Term}) {i})", elemType!)})))";
            same = isImmArr
                ? $"(or (and (seq_is_default_{seqId} {l.Term}) (seq_is_default_{seqId} {r.Term})) (and (not (seq_is_default_{seqId} {l.Term})) (not (seq_is_default_{seqId} {r.Term})) {items}))"
                : $"(or (= {l.Term} {r.Term}) {items})";
            return true;
        }

        if (_types.TryGetDictionaryInfo(lType, out _, out var dictId, out var kType, out var vType))
        {
            var kSort = _types.GetSort(kType!);
            same = $"(or (= {l.Term} {r.Term}) (and (= (map_count_{dictId} {l.Term}) (map_count_{dictId} {r.Term})) " +
                   $"(forall (({i} {kSort})) (and (= (select (map_has_{dictId} {l.Term}) {i}) (select (map_has_{dictId} {r.Term}) {i})) " +
                   $"(=> (select (map_has_{dictId} {l.Term}) {i}) {EqualityTerm($"(select (map_data_{dictId} {l.Term}) {i})", $"(select (map_data_{dictId} {r.Term}) {i})", vType!)})))))";
            return true;
        }

        if (_types.TryGetSetInfo(lType, out _, out var setId, out var setElem))
        {
            var eSort = _types.GetSort(setElem!);
            same = $"(or (= {l.Term} {r.Term}) (and (= (set_count_{setId} {l.Term}) (set_count_{setId} {r.Term})) " +
                   $"(forall (({i} {eSort})) (= (select (set_has_{setId} {l.Term}) {i}) (select (set_has_{setId} {r.Term}) {i})))))";
            return true;
        }

        if (_types.TryGetStackQueueInfo(lType, out _, out var sqId, out var sqElem, out _))
        {
            same = $"(and (= (sq_count_{sqId} {l.Term}) (sq_count_{sqId} {r.Term})) " +
                   $"(forall (({i} Int)) (=> (and (>= {i} 0) (< {i} (sq_count_{sqId} {l.Term}))) " +
                   $"{EqualityTerm($"(select (sq_elems_{sqId} {l.Term}) {i})", $"(select (sq_elems_{sqId} {r.Term}) {i})", sqElem!)})))";
            return true;
        }

        return false;
    }
}
