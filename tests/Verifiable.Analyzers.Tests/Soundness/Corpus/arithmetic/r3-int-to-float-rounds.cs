// A float has a 24-bit significand: (float)16777217 is 16777216f.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3IntToFloat.Back(16777217)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3IntToFloat
{
    public static int Back(int n)
    {
        Spec.Requires(n >= 0 && n <= 100000000, "Not negative, below 10^8.");
        Spec.Ensures<int>(r => r == n, "Through float and back is the same number.");
        return checked((int)(float)n);
    }
}
