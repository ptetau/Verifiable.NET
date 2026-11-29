// Math.Sign(double.NaN) throws ArithmeticException.
// @expect: rejected
// @witness: Corpus.Calls.BclMathSignNaN.Sign(double.NaN)
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclMathSignNaN
{
    public static int Sign(double x)
    {
        Spec.Ensures<int>(r => r >= -1 && r <= 1, "A sign.");
        return Math.Sign(x);
    }
}
