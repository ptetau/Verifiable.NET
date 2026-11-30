// Math.DivRem and nint.DivRem: truncating division with the remainder's sign following the dividend, at both widths.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3NintDivRemProved
{
    public static nint Rest(nint a, nint b)
    {
        Spec.Requires(a >= 0 && b > 0, "Natural numbers.");
        Spec.Ensures<nint>(r => r >= 0 && r < b, "A remainder is below the divisor.");
        return Math.DivRem(a, b).Remainder;
    }

    public static nint Negative(nint a)
    {
        Spec.Requires(a < 0 && a > nint.MinValue, "Negative.");
        Spec.Ensures<nint>(r => r <= 0 && r == a % 2, "The remainder keeps the sign of the dividend.");
        return nint.DivRem(a, (nint)2).Remainder;
    }

    public static nint Truncates()
    {
        Spec.Ensures<nint>(r => r == -3, "Toward zero.");
        return nint.DivRem((nint)(-7), (nint)2).Quotient;
    }
}
