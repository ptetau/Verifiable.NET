// MaxNumber returns the number when the other operand is NaN (unlike Math.Max, which returns NaN).
// @expect: rejected
// @witness: Corpus.Arithmetic.FloatMaxNumberNanWinsClaim.Larger(double.NaN, 1.0)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class FloatMaxNumberNanWinsClaim
{
    public static double Larger(double a, double b)
    {
        Spec.Ensures<double>(r => double.IsNaN(r) == (double.IsNaN(a) || double.IsNaN(b)), "NaN spreads.");
        return double.MaxNumber(a, b);
    }
}
