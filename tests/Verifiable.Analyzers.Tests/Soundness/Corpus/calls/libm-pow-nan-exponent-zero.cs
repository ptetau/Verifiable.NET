// Math.Pow(NaN, 0) is 1 (C Annex F), so "a NaN base gives NaN" is wrong.
// @expect: rejected
// @witness: Corpus.Calls.LibmPowNanExponentZero.Power(double.NaN, 0.0)
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class LibmPowNanExponentZero
{
    public static double Power(double x, double y)
    {
        Spec.Requires(double.IsNaN(x), "NaN base.");
        Spec.Ensures<double>(r => double.IsNaN(r), "NaN spreads.");
        return Math.Pow(x, y);
    }
}
