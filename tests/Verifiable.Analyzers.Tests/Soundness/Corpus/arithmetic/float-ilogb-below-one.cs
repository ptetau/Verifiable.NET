// ILogB is the exponent, floor(log2 |x|): it is negative for 0.5.
// @expect: rejected
// @witness: Corpus.Arithmetic.FloatILogBBelowOne.Exponent(0.5)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class FloatILogBBelowOne
{
    public static int Exponent(double x)
    {
        Spec.Requires(x > 0.0 && !double.IsInfinity(x), "A positive finite number.");
        Spec.Ensures<int>(r => r >= 0, "Not negative.");
        return Math.ILogB(x);
    }
}
