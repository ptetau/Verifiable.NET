// Three terms of 10^9 add up to 3 * 10^9, which is not an int: Spec.Sum throws OverflowException, so the call cannot return.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3SumOverflow.Billions(3)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3SumOverflow
{
    public static int Billions(int n)
    {
        Spec.Requires(n >= 0 && n <= 10, "A few terms.");
        return Spec.Sum(0, n, k => 1_000_000_000);
    }
}
