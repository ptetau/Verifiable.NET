// Math.Round(x, digits) throws ArgumentOutOfRangeException when digits is negative (and, before .NET 11, above 15);
// the name-trusted overload had no model.
// @expect: rejected
// @witness: Corpus.Calls.BclMathRoundDigits.Round(1.5, -1)
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclMathRoundDigits
{
    public static double Round(double x, int digits)
    {
        Spec.Requires(digits >= -1 && digits <= 20, "A few digits.");
        Spec.Ensures<double>(r => true, "Returns.");
        return Math.Round(x, digits);
    }
}
