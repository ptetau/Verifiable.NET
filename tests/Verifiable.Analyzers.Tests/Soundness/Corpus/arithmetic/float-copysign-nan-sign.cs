// double.NaN has its sign bit set, so Math.CopySign(1.0, double.NaN) is -1.0, not 1.0.
// @expect: rejected
// @witness: Corpus.Arithmetic.FloatCopySignNanSign.Positive(double.NaN)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class FloatCopySignNanSign
{
    public static double Positive(double sign)
    {
        Spec.Ensures<double>(r => r == 1.0, "A NaN is not negative.");
        return Math.CopySign(1.0, sign);
    }
}
