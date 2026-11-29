// The loop starts at 1, so the total misses the term at 0 (which is 1, not 0): the result is one short of Spec.Sum(0, n, ...).
// @expect: rejected
// @witness: Corpus.Calls.R3SumWrongStart.Total(3)
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class R3SumWrongStart
{
    public static long Total(int n)
    {
        Spec.Requires(n >= 1 && n <= 1000, "Small n.");
        Spec.Ensures<long>(r => r == Spec.Sum(0, n, k => (long)k + 1), "1 + 2 + ... + n.");
        long total = 0;
        for (var i = 1; i < n; i++)
        {
            Spec.LoopInvariant(i >= 1 && i <= n && total >= 0 && total <= 1001L * i, "Bounded.");
            Spec.Decreases(n - i, "i goes up.");
            total += i + 1;
        }
        return total;
    }
}
