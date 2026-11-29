// A correct program: the square root of a number that is not negative (and so not NaN) is not negative; -0.0 >= 0.0 holds.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3SqrtNonNegative
{
    public static double Root(double x)
    {
        Spec.Requires(x >= 0.0, "Not negative.");
        Spec.Ensures<double>(r => r >= 0.0, "Not negative either.");
        return Math.Sqrt(x);
    }

    public static double Size(double x)
    {
        Spec.Requires(!double.IsNaN(x), "A number.");
        Spec.Ensures<double>(r => r >= 0.0 && (r == x || r == -x), "The magnitude.");
        return Math.Abs(x);
    }
}
