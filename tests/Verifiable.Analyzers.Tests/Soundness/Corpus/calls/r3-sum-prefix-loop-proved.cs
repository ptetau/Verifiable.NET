// A running total in a loop is the Spec.Sum of the terms before i: one unfolding of the sum is the step of the invariant.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class R3SumPrefix
{
    public static long Stairs(int n)
    {
        Spec.Requires(n >= 0 && n <= 100_000, "Small n.");
        Spec.Ensures<long>(r => r == Spec.Sum(0, n, k => 3L * k + 1), "1 + 4 + 7 + ... over the first n steps.");
        long total = 0;
        for (var i = 0; i < n; i++)
        {
            Spec.LoopInvariant(i >= 0 && i <= n && total >= 0 && total <= 300_001L * i &&
                total == Spec.Sum(0, i, k => 3L * k + 1), "total is the sum of the steps below i.");
            Spec.Decreases(n - i, "i goes up.");
            total += 3L * i + 1;
        }
        return total;
    }
}
