// A correct program: Min and Max of an ImmutableSortedSet<int> are its least and greatest members, and default(int) when it is
// empty (they do not throw).
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SortedSetMinMaxProved
{
    public static int Spread(int a, int b)
    {
        Spec.Requires(a > -1000 && a < 1000 && b > -1000 && b < 1000, "Small.");
        Spec.Ensures<int>(r => r == (a > b ? a - b : b - a), "Max - Min.");
        var s = ImmutableSortedSet<int>.Empty.Add(a).Add(b);
        return s.Max - s.Min;
    }

    public static int EmptyMin(int a)
    {
        Spec.Ensures<int>(r => r == 0, "default(int).");
        return ImmutableSortedSet<int>.Empty.Add(a).Remove(a).Min;
    }

    public static int Lookup(int k)
    {
        Spec.Ensures<int>(r => r == (k == 3 ? 30 : -1), "A sorted map is a map.");
        var d = ImmutableSortedDictionary<int, int>.Empty.Add(3, 30).SetItem(4, 40).Remove(4);
        return d.TryGetValue(k, out var v) ? v : -1;
    }
}
