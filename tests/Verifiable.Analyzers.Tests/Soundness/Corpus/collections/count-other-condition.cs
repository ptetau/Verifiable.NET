// Counting the items that are not negative is not counting the positive ones: a zero is the difference.
// @expect: rejected
// @witness: Corpus.Collections.CountOtherCondition.Positive(System.Collections.Immutable.ImmutableList.Create(0))
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class CountOtherCondition
{
    public static int Positive(ImmutableList<int> xs)
    {
        Spec.Ensures<int>(r => r == Spec.Sum(0, xs.Count, k => xs[k] > 0 ? 1 : 0), "One for each positive item.");
        return xs.Count(x => x >= 0);
    }
}
