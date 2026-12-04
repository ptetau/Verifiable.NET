// TryGetValue gives default(TValue) when the key is not there, so the out value is not always one the map holds.
// @expect: rejected
// @witness: Corpus.Collections.MapTryGetValueValueMayBeDefault.Read(3)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class MapTryGetValueValueMayBeDefault
{
    public static int Read(int k)
    {
        Spec.Ensures<int>(r => r >= 10, "Wrong: every value in the map is at least 10.");
        var d = ImmutableDictionary<int, int>.Empty.Add(1, 10).Add(2, 20);
        d.TryGetValue(k, out var v);
        return v;
    }
}
