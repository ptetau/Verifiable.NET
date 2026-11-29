// A correct program: once NaN is ruled out with double.IsNaN, the comparisons cover every other double.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3DoubleIsNan
{
    public static double Clamp01(double x)
    {
        Spec.Ensures<double>(r => r >= 0.0 && r <= 1.0, "Between 0 and 1.");
        if (double.IsNaN(x))
        {
            return 0.0;
        }
        return x < 0.0 ? 0.0 : x > 1.0 ? 1.0 : x;
    }

    public static bool SelfEqual(double x)
    {
        Spec.Ensures<bool>(r => r == !double.IsNaN(x), "Only NaN differs from itself.");
        return x == x;
    }

    public static bool IsNan(double x)
    {
        Spec.Ensures<bool>(r => r == double.IsNaN(x), "The NaN pattern matches NaN.");
        return x is double.NaN;
    }
}
