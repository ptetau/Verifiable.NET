// `double.Clamp` (not `Math.Clamp`) returns NaN when a bound is NaN on .NET 10 and later, so "never NaN" is false there; it must not be proved (#381).
// @expect: rejected
// @witness: Corpus.Arithmetic.DoubleClampNanBound.IsNaNResult()
// @witness: Corpus.Arithmetic.DoubleClampNanBound.IsNaNResultAnyX(1.0)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class DoubleClampNanBound
{
    public static bool IsNaNResult()
    {
        Spec.Ensures<bool>(r => !r, "the clamp is never NaN");
        return double.IsNaN(double.Clamp(double.MinValue, 4503599627370496.5, double.NaN));
    }

    public static bool IsNaNResultAnyX(double x)
    {
        Spec.Requires(!double.IsNaN(x), "x is a number");
        Spec.Ensures<bool>(r => !r, "the clamp is never NaN");
        return double.IsNaN(double.Clamp(x, 1.0, double.NaN));
    }
}
