// A correct program: Min and Max of a non-empty sequence of ints are its least and greatest items.
// @expect: proved
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class LinqMinMaxProved
{
    public static int Spread(int a, int b, int c)
    {
        Spec.Requires(a > -1000 && a < 1000 && b > -1000 && b < 1000 && c > -1000 && c < 1000, "Small.");
        Spec.Ensures<int>(r => r >= 0, "Max is at least Min.");
        var xs = ImmutableArray.Create(a, b, c);
        return xs.Max() - xs.Min();
    }

    public static long Least(long a)
    {
        Spec.Ensures<long>(r => r == (a < 5L ? a : 5L), "The least.");
        return ImmutableList.Create(5L, a).Min();
    }
}
