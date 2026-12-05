// BitIncrement of +Infinity is +Infinity, so the result is not always above the argument.
// @expect: rejected
// @witness: Corpus.Arithmetic.FloatBitIncrementInfinityStays.Up(double.PositiveInfinity)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class FloatBitIncrementInfinityStays
{
    public static double Up(double x)
    {
        Spec.Requires(!double.IsNaN(x), "A number.");
        Spec.Ensures<double>(r => r > x, "Always above.");
        return Math.BitIncrement(x);
    }
}
