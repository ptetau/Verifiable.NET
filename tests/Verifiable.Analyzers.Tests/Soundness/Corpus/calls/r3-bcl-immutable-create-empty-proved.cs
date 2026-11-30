// A correct program: ImmutableDictionary.Create<K, V>() and ImmutableHashSet.Create<T>() are empty.
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclImmutableCreateEmptyProved
{
    public static int CountBoth(int key)
    {
        Spec.Ensures<int>(r => r == 1, "One entry in the dictionary, none in the set.");
        var d = ImmutableDictionary.Create<int, int>().Add(key, 1);
        var h = ImmutableHashSet.Create<int>();
        return d.Count + h.Count;
    }

    public static bool Empty()
    {
        Spec.Ensures<bool>(r => r, "Both start empty.");
        return ImmutableDictionary.Create<string, int>().Count == 0 && ImmutableHashSet.Create<string>().Count == 0;
    }
}
