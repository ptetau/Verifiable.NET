// Math.DivRem of nuint throws DivideByZeroException for a zero divisor.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3NuintDivRemByZero.Rest(5, 0)
// @witness: Corpus.Arithmetic.R3NuintDivRemByZero.Quotient(5, 0)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3NuintDivRemByZero
{
    public static nuint Rest(nuint a, nuint b)
    {
        Spec.Ensures<nuint>(r => r <= a, "At most the dividend.");
        return Math.DivRem(a, b).Remainder;
    }

    public static nuint Quotient(nuint a, nuint b)
    {
        Spec.Ensures<nuint>(r => r <= a, "At most the dividend.");
        return nuint.DivRem(a, b).Quotient;
    }
}
