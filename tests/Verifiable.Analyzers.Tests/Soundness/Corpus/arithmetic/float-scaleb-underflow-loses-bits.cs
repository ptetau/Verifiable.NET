// ScaleB rounds once: the smallest subnormal halved is 0 (ties to even), so scaling down and up again does not give x back.
// @expect: rejected
// @witness: Corpus.Arithmetic.FloatScaleBUnderflowLosesBits.RoundTrip(double.Epsilon)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class FloatScaleBUnderflowLosesBits
{
    public static double RoundTrip(double x)
    {
        Spec.Requires(x > 0.0 && !double.IsInfinity(x), "A positive finite number.");
        Spec.Ensures<double>(r => r == x, "Halving and doubling give x back.");
        return Math.ScaleB(Math.ScaleB(x, -1), 1);
    }
}
