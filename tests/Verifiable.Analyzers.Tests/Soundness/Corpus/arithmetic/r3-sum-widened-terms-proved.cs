// Fewer than 2^32 int terms always fit in a long, so a long sum of int terms needs no bound at all.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3SumWidened
{
    public static long Total(int n)
    {
        Spec.Requires(n <= 100_000, "Not too slow to run.");
        Spec.Ensures<long>(r => r == Spec.Sum(0, n, k => (long)k), "0 + 1 + ... + (n - 1).");
        return Spec.Sum(0, n, k => (long)k);
    }
}
