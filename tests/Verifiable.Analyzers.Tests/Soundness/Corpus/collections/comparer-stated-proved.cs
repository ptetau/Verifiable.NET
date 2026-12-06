// #267 controls: a collection built here from Empty or Create() uses the default comparer, through a record, a with copy and a
// tuple; one that came in is modelled once its comparer is stated; Count and IsEmpty need no comparer; Clear of a non-empty
// collection with the default comparers is Empty; SetItem keeps an equal old value.
// @expect: proved
using System.Collections.Generic;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public sealed record ComparerProvedBox(ImmutableHashSet<int> Items, int Tag);

[Verifiable]
public sealed record ComparerProvedHolder(ImmutableHashSet<int> Set);

[Verifiable]
public static class ComparerStatedProved
{
    public static bool Local(int x, int y)
    {
        Spec.Ensures<bool>(r => r == (x == y), "Membership under the default comparer.");
        var b = new ComparerProvedBox(ImmutableHashSet<int>.Empty.Add(x), 0);
        var c = b with { Tag = 1 };
        var t = (c.Items, 2);
        return t.Items.Contains(y);
    }

    public static int Dict(int k, int v)
    {
        Spec.Ensures<int>(r => r == (k == 1 ? v : 7), "Lookups in a dictionary built here.");
        var d = ImmutableDictionary.Create<int, int>().SetItem(1, 7).SetItem(k, v);
        return d[1];
    }

    public static int SortedMin(int a, int b)
    {
        Spec.Ensures<int>(r => r == (a < b ? a : b), "The least of two.");
        return ImmutableSortedSet<int>.Empty.Add(a).Add(b).Min;
    }

    public static bool ClearToEmpty(int x)
    {
        Spec.Ensures<bool>(r => r, "A non-empty set with the default comparer clears to Empty.");
        var s = ImmutableHashSet<int>.Empty.Add(x);
        return new ComparerProvedHolder(s.Clear()) == new ComparerProvedHolder(ImmutableHashSet<int>.Empty);
    }

    public static bool KeptZero()
    {
        Spec.Ensures<bool>(r => r, "The old 0.0 stays: 1 / 0.0 is +Infinity.");
        var d = ImmutableDictionary<int, double>.Empty.SetItem(1, 0.0).SetItem(1, -0.0);
        return 1.0 / d[1] > 0;
    }

    public static bool Stated(ImmutableHashSet<int> s, int x)
    {
        Spec.Requires(s.KeyComparer == EqualityComparer<int>.Default, "The default comparer.");
        Spec.Requires(x < int.MaxValue, "x + 1 fits.");
        Spec.Requires(!s.Contains(x + 1), "x + 1 is not there.");
        Spec.Ensures<bool>(r => !r, "Adding x does not add x + 1.");
        return s.Add(x).Contains(x + 1);
    }

    public static int StatedDict(ImmutableDictionary<int, int> d, int v)
    {
        Spec.Requires(d.KeyComparer == EqualityComparer<int>.Default && d.ValueComparer == EqualityComparer<int>.Default, "The default comparers.");
        Spec.Ensures<int>(r => r == v, "The value just set.");
        return d.SetItem(3, 0).SetItem(1, v)[1];
    }

    public static int SizeOnly(ImmutableHashSet<int> s)
    {
        Spec.Requires(s.Count < 1000, "Small.");
        Spec.Ensures<int>(r => r == s.Count + (s.IsEmpty ? 1 : 0), "Count and IsEmpty compare nothing.");
        return s.IsEmpty ? 1 : s.Count;
    }

    public static bool Guarded(ImmutableHashSet<int> s, int x)
    {
        Spec.Ensures<bool>(r => r, "An added member, or a set with another comparer.");
        if (s.KeyComparer != EqualityComparer<int>.Default) return true;
        return s.Add(x).Contains(x);
    }
}
