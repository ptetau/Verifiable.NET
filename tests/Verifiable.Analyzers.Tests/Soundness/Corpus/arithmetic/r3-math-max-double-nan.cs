// Math.Max(1.0, double.NaN) is NaN (NaN propagates), which is not >= 1.0.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3MaxNan.Biggest(1.0, double.NaN)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3MaxNan
{
    public static double Biggest(double a, double b)
    {
        Spec.Ensures<double>(r => r >= a, "At least the first.");
        return Math.Max(a, b);
    }
}
