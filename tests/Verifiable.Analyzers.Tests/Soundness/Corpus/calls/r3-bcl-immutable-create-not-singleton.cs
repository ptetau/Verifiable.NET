// ImmutableHashSet.Create<T>() is empty, so a set that adds one item has one item, not two.
// @expect: rejected
// @witness: Corpus.Calls.BclImmutableCreateCount.Run(3)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclImmutableCreateCount
{
    public static int Run(int x)
    {
        Spec.Ensures<int>(r => r == 2, "Claims the set started with an item.");
        return ImmutableHashSet.Create<int>().Add(x).Count;
    }
}
