// Remove(item) removes nothing when the item is not there: the count does not always go down.
// @expect: rejected
// @witness: Corpus.Collections.SeqRemoveAbsentKeepsCount.Drop(9)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SeqRemoveAbsentKeepsCount
{
    public static int Drop(int x)
    {
        Spec.Ensures<int>(r => r == 2, "Wrong: one item fewer.");
        return ImmutableArray.Create(1, 2, 3).Remove(x).Length;
    }
}
