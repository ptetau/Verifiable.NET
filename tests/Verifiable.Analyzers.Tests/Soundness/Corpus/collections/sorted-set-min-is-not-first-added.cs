// Min of a sorted set is the least member, not the first one added.
// @expect: rejected
// @witness: Corpus.Collections.SortedSetMinIsNotFirstAdded.Least(5, 1)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SortedSetMinIsNotFirstAdded
{
    public static int Least(int a, int b)
    {
        Spec.Ensures<int>(r => r == a, "Wrong: the first added.");
        return ImmutableSortedSet<int>.Empty.Add(a).Add(b).Min;
    }
}
