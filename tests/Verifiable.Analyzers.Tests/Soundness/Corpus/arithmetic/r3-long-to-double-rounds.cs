// A long past 2^53 does not fit a double exactly: (double)9007199254740993 is 9007199254740992.0.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3LongToDouble.RoundTrip(9007199254740993)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3LongToDouble
{
    public static long RoundTrip(long n)
    {
        Spec.Requires(n > 0 && n < 1000000000000000000, "Positive, below 10^18.");
        Spec.Ensures<long>(r => r == n, "Through double and back is the same number.");
        return checked((long)(double)n);
    }
}
