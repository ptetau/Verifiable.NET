// !(x < y) does not mean x >= y for doubles: with a NaN both are false, so this "maximum" returns NaN, which is not >= x.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3DoubleNanMax.Max(double.NaN, 1.0)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3DoubleNanMax
{
    public static double Max(double x, double y)
    {
        Spec.Ensures<double>(r => r >= x && r >= y, "The larger of the two.");
        return x < y ? y : x;
    }
}
