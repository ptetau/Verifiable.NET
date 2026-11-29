// A record's == compares an ImmutableDictionary field by reference: SetItem builds a new dictionary even with the same entries.
// @expect: rejected
// @witness: Corpus.Types.RecordDictFieldReference.Same(1, 2)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

public readonly record struct Prices(ImmutableDictionary<int, int> Map);

[Verifiable]
public static class RecordDictFieldReference
{
    public static bool Same(int k, int v)
    {
        Spec.Ensures<bool>(r => r == true, "Setting the same entries twice gives equal records.");
        var a = new Prices(ImmutableDictionary<int, int>.Empty.SetItem(k, v));
        var b = new Prices(ImmutableDictionary<int, int>.Empty.SetItem(k, v));
        return a == b;
    }
}
