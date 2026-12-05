// A default ImmutableArray as the keys of RemoveRange throws InvalidOperationException.
// @expect: rejected
// @witness: Corpus.Collections.MapRemoveRangeDefaultArray.Drop(1)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class MapRemoveRangeDefaultArray
{
    public static int Drop(int x)
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: nothing removed.");
        return ImmutableDictionary<int, int>.Empty.Add(x, x).RemoveRange(default(ImmutableArray<int>)).Count;
    }
}
