// Enumerable.Sum adds in order with checked arithmetic: it throws OverflowException when a partial sum overflows, even when
// the total would fit.
// @expect: rejected
// @witness: Corpus.Collections.LinqSumPartialOverflow.Total(1)
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class LinqSumPartialOverflow
{
    public static int Total(int a)
    {
        Spec.Requires(a > 0 && a < 1000, "Positive.");
        Spec.Ensures<int>(r => r == int.MaxValue, "Wrong: the total fits, so nothing throws.");
        return ImmutableArray.Create(int.MaxValue, a, -a).Sum();
    }
}
