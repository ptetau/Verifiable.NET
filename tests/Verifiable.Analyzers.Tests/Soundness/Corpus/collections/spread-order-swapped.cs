// The spread comes after y, so y is at index 0, not at the end.
// @expect: rejected
// @witness: Corpus.Collections.SpreadOrderSwapped.Put(System.Collections.Immutable.ImmutableList.Create(1, 2), 3)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SpreadOrderSwapped
{
    public static ImmutableList<int> Put(ImmutableList<int> xs, int y)
    {
        Spec.Requires(xs.Count < 1000, "Small.");
        Spec.Ensures<ImmutableList<int>>(r => r[xs.Count] == y, "At the end.");
        return [y, .. xs];
    }
}
