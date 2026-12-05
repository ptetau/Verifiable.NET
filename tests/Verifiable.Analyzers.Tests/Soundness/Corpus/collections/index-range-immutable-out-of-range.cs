// a[^0] reads one past the end, and a range with its start after its end or its end past the array throws.
// @expect: rejected
// @witness: Corpus.Collections.IndexRangeImmutableOutOfRange.Last(System.Collections.Immutable.ImmutableArray.Create(1, 2), 0)
// @witness: Corpus.Collections.IndexRangeImmutableOutOfRange.Part(System.Collections.Immutable.ImmutableArray.Create(1, 2), 2, 1)
// @witness: Corpus.Collections.IndexRangeImmutableOutOfRange.Part(System.Collections.Immutable.ImmutableArray.Create(1, 2), 0, 3)
// @witness: Corpus.Collections.IndexRangeImmutableOutOfRange.ListLast(System.Collections.Immutable.ImmutableList.Create(1, 2), 3)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class IndexRangeImmutableOutOfRange
{
    public static int Last(ImmutableArray<int> a, int k)
    {
        Spec.Requires(!a.IsDefault && k >= 0, "A distance from the end.");
        Spec.Ensures<int>(r => r == a[0], "Any item counts.");
        return a[^k];
    }

    public static int Part(ImmutableArray<int> a, int from, int to)
    {
        Spec.Requires(!a.IsDefault && from >= 0 && to >= 0, "Two positions.");
        Spec.Ensures<int>(r => r >= 0, "A length is never negative.");
        return a[from..to].Length;
    }

    public static int ListLast(ImmutableList<int> l, int k)
    {
        Spec.Requires(l is not null && k >= 0, "A distance from the end.");
        Spec.Ensures<int>(r => r == l[0], "Any item counts.");
        return l[^k];
    }
}
