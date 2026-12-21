// `Math.Clamp` treats a NaN bound as "no bound" on every runtime: it is not `double.Clamp`, and its model stays exact (#381).
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class ProvedMathClampNanBound
{
    public static bool NotNaN()
    {
        Spec.Ensures<bool>(r => !r, "a NaN bound is skipped by Math.Clamp");
        return double.IsNaN(Math.Clamp(5.0, 1.0, double.NaN));
    }

    public static double Bounded(double x)
    {
        Spec.Requires(!double.IsNaN(x), "x is a number");
        Spec.Ensures<double>(r => r >= 0.0 && r <= 1.0, "inside the bounds");
        return double.Clamp(x, 0.0, 1.0);
    }
}
