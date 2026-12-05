// A correct program: SetItems adds new keys and replaces values; RemoveRange removes the keys that are there, a repeated or
// missing key changes nothing more.
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class MapSetItemsRemoveRangeProved
{
    public static int Replaced(int x)
    {
        Spec.Ensures<int>(r => r == x, "The items win.");
        var d = ImmutableDictionary<int, int>.Empty.Add(1, 1);
        return d.SetItems(ImmutableDictionary<int, int>.Empty.Add(1, x))[1];
    }

    public static int Added(int x)
    {
        Spec.Ensures<int>(r => r == 2, "A new key.");
        var d = ImmutableDictionary<int, int>.Empty.Add(1, 1);
        return d.SetItems(ImmutableDictionary<int, int>.Empty.Add(2, x)).Count;
    }

    public static int Removed(int k)
    {
        Spec.Ensures<int>(r => r == (k == 1 || k == 2 ? 1 : 2), "Each key that is there, once.");
        var d = ImmutableDictionary<int, int>.Empty.Add(1, 1).Add(2, 2);
        return d.RemoveRange(ImmutableList.Create(k, k)).Count;
    }
}
