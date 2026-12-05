// a[..] and a[^1] read Length first, and the Length of a default ImmutableArray throws NullReferenceException.
// @expect: rejected
// @witness: Corpus.Collections.IndexRangeDefaultArray.All(default(System.Collections.Immutable.ImmutableArray<int>))
// @witness: Corpus.Collections.IndexRangeDefaultArray.Last(default(System.Collections.Immutable.ImmutableArray<int>))
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class IndexRangeDefaultArray
{
    public static int All(ImmutableArray<int> a)
    {
        Spec.Ensures<int>(r => r >= 0, "A length is never negative.");
        return a[..].Length;
    }

    public static int Last(ImmutableArray<int> a)
    {
        Spec.Ensures<int>(r => r == r, "Returns.");
        return a[^1];
    }
}
