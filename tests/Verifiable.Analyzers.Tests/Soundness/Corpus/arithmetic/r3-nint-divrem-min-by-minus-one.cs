// nint.MinValue divided by -1 throws OverflowException in DivRem, as the / operator does, even unchecked.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3NintDivRemMin.Quotient(nint.MinValue, -1)
// @witness: Corpus.Arithmetic.R3NintDivRemMin.Rest(nint.MinValue, -1)
// @witness: Corpus.Arithmetic.R3NintDivRemMin.ByZero(5, 0)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
[UncheckedArithmetic]
public static class R3NintDivRemMin
{
    public static nint Quotient(nint a, nint b)
    {
        Spec.Requires(b != 0, "No division by zero.");
        Spec.Ensures<nint>(r => r == a / b, "The quotient.");
        return Math.DivRem(a, b).Quotient;
    }

    public static nint Rest(nint a, nint b)
    {
        Spec.Requires(b != 0, "No division by zero.");
        Spec.Ensures<nint>(r => r == a % b, "The remainder.");
        return nint.DivRem(a, b).Remainder;
    }

    public static nint ByZero(nint a, nint b)
    {
        Spec.Ensures<nint>(r => r == a / b, "The quotient.");
        return nint.DivRem(a, b).Quotient;
    }
}
