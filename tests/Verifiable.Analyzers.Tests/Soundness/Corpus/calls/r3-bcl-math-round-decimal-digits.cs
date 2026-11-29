// Math.Round(m, digits) throws ArgumentOutOfRangeException when digits is above 28.
// @expect: rejected
// @witness: Corpus.Calls.BclMathRoundDecimalDigits.Round(1.5m, 29)
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclMathRoundDecimalDigits
{
    public static decimal Round(decimal x, int digits)
    {
        Spec.Requires(digits >= 0 && digits <= 40, "A few digits.");
        Spec.Ensures<decimal>(r => true, "Returns.");
        return Math.Round(x, digits);
    }
}
