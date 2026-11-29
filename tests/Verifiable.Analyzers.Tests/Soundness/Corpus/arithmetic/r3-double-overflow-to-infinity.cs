// Doubles overflow to infinity: x * 2.0 is +Infinity for x = +Infinity (and for x near double.MaxValue), and Infinity is not > Infinity.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3DoubleInfinity.Twice(double.PositiveInfinity)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3DoubleInfinity
{
    public static double Twice(double x)
    {
        Spec.Requires(x > 0.0, "Positive.");
        Spec.Ensures<double>(r => r > x, "Doubling a positive number makes it bigger.");
        return x * 2.0;
    }
}
