// A correct program: Sum adds the items; with small items every partial sum fits.
// @expect: proved
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class LinqSumProved
{
    public static int Total(int a, int b)
    {
        Spec.Requires(a > -1000 && a < 1000 && b > -1000 && b < 1000, "Small.");
        Spec.Ensures<int>(r => r == a + b + 3, "The items added up.");
        return ImmutableList.Create(a, b, 3).Sum();
    }

    public static long Big(int a)
    {
        Spec.Ensures<long>(r => r == (long)int.MaxValue * 2, "A long sum of big items.");
        return ImmutableArray.Create((long)int.MaxValue, (long)int.MaxValue).Sum();
    }

    public static int Squares(int a)
    {
        Spec.Requires(a >= 0 && a <= 100, "Small.");
        Spec.Ensures<int>(r => r == a * a + 1, "A selector.");
        return ImmutableList.Create(a, 1).Sum(x => x * x);
    }
}
