// Math.Abs(double.NaN) is NaN, and NaN >= 0.0 is false.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3AbsNan.Size(double.NaN)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3AbsNan
{
    public static double Size(double x)
    {
        Spec.Ensures<double>(r => r >= 0.0, "A size is not negative.");
        return Math.Abs(x);
    }
}
