// TryGetValue and GetValueOrDefault throw ArgumentNullException for a null key, like the indexer.
// @expect: rejected
// @witness: Corpus.Collections.MapTryGetValueNullKey.Has(null!)
// @witness: Corpus.Collections.MapTryGetValueNullKey.Get(null!)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class MapTryGetValueNullKey
{
    public static bool Has(string? key)
    {
        Spec.Ensures<bool>(r => !r, "Nothing in an empty map.");
        return ImmutableDictionary<string, int>.Empty.TryGetValue(key!, out _);
    }

    public static int Get(string? key)
    {
        Spec.Ensures<int>(r => r == 5, "The default given.");
        return ImmutableDictionary<string, int>.Empty.GetValueOrDefault(key!, 5);
    }
}
