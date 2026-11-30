// Math.DivRem and nuint.DivRem: the quotient and remainder of an unsigned division, at both widths of the process.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3NuintDivRemProved
{
    public static nuint Rest(nuint a, nuint b)
    {
        Spec.Requires(b != 0, "No division by zero.");
        Spec.Ensures<nuint>(r => r < b && r <= a, "A remainder is below the divisor.");
        var (_, rem) = Math.DivRem(a, b);
        return rem;
    }

    public static nuint Share(nuint a, nuint b)
    {
        Spec.Requires(b != 0, "No division by zero.");
        Spec.Ensures<nuint>(r => r <= a && r == a / b, "A quotient is at most the dividend.");
        return nuint.DivRem(a, b).Quotient;
    }

    public static nuint TenthOfMax()
    {
        Spec.Ensures<nuint>(r => r <= nuint.MaxValue / 10, "Spread over ten.");
        return Math.DivRem(nuint.MaxValue, (nuint)10).Quotient;
    }
}
