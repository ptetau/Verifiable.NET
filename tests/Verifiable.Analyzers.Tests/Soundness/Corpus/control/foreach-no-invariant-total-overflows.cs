// With no invariant, the running total has no bound, so adding to it may overflow.
// @expect: rejected
// @witness: Corpus.Control.ForeachTotalOverflows.Run(System.Collections.Immutable.ImmutableList.Create(int.MaxValue, 1))
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Control;

[Verifiable]
public static class ForeachTotalOverflows
{
    public static int Run(ImmutableList<int> xs)
    {
        var total = 0;
        foreach (var x in xs)
        {
            total = checked(total + x);
        }
        return total;
    }
}
