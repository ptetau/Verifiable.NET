// A loop that adds from the end: the invariant is the sum of the items from j on, and the step at the start of a
// range (Sum(j - 1, n) = xs[j - 1] + Sum(j, n)) carries it.
// @expect: proved
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class SumCountdownLoop
{
    public static long Total(ImmutableArray<int> xs)
    {
        Spec.Requires(!xs.IsDefault && xs.Length <= 1000 && xs.All(x => x >= -1000 && x <= 1000), "Small items.");
        Spec.Ensures<long>(r => r == Spec.Sum(0, xs.Length, i => (long)xs[i]), "The total.");
        long total = 0;
        var j = xs.Length;
        while (j > 0)
        {
            Spec.LoopInvariant(0 <= j && j <= xs.Length && total >= -1000L * (xs.Length - j) && total <= 1000L * (xs.Length - j) &&
                total == Spec.Sum(j, xs.Length, i => (long)xs[i]), "The items from j on.");
            Spec.Decreases(j, "j goes down.");
            j--;
            total += xs[j];
        }
        return total;
    }

    public static long Odd(int n)
    {
        Spec.Requires(n >= 0 && n <= 10000, "Small n.");
        Spec.Ensures<long>(r => r == Spec.Sum(0, n, k => (long)(k % 2)), "How many odd numbers are below n.");
        long total = 0;
        var j = n;
        while (j > 0)
        {
            Spec.LoopInvariant(j >= 0 && j <= n && total >= 0 && total <= n - j && total == Spec.Sum(j, n, k => (long)(k % 2)), "From j on.");
            Spec.Decreases(j, "j goes down.");
            j--;
            total += j % 2;
        }
        return total;
    }
}
