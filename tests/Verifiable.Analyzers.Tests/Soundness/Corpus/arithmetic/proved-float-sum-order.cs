// A correct program: Spec.Sum over double and float adds from +0.0, left to right, with one rounding per term, and never throws.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class ProvedFloatSumOrder
{
    public static double Empty()
    {
        Spec.Ensures<double>(r => r == 0.0 && !double.IsNegative(r), "An empty sum is +0.0.");
        return Spec.Sum(0, 0, k => (double)k);
    }

    public static double NegativeZeros()
    {
        Spec.Ensures<double>(r => r == 0.0 && !double.IsNegative(r), "+0.0 + -0.0 is +0.0.");
        return Spec.Sum(0, 2, k => -0.0);
    }

    public static double LeftToRight(double a, double b)
    {
        Spec.Ensures<double>(r => r.Equals((0.0 + a) + b), "Left to right.");
        return Spec.Sum(0, 2, k => k == 0 ? a : b);
    }

    public static double Overflow()
    {
        Spec.Ensures<double>(r => double.IsPositiveInfinity(r), "Overflow is an infinity, not an exception.");
        return Spec.Sum(0, 2, k => double.MaxValue);
    }

    public static float Single(float a)
    {
        Spec.Ensures<float>(r => r.Equals(0f + a), "One term.");
        return Spec.Sum(0, 1, k => a);
    }
}
