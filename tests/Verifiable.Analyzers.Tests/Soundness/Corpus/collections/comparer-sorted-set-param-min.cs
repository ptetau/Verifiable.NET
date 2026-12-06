// #267: a sorted set that came in may use any order. Under a reversed one, Min is the greatest member.
// @expect: rejected
// @witness: Corpus.Collections.ComparerSortedParam.SortedMin(Corpus.Collections.ComparerSortedParamMake.Reversed())
using System.Collections.Generic;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Unverifiable]
public static class ComparerSortedParamMake
{
    public static ImmutableSortedSet<int> Reversed() => ImmutableSortedSet.Create<int>(Comparer<int>.Create((a, b) => b.CompareTo(a)));
}

[Verifiable]
public static class ComparerSortedParam
{
    public static int SortedMin(ImmutableSortedSet<int> s)
    {
        Spec.Requires(s.Count == 0, "Empty.");
        Spec.Ensures<int>(r => r == 1, "Wrong: Min is the first in the set's own order, not the least int.");
        return s.Add(1).Add(2).Min;
    }
}
