// The remainder of 7 / 2 is 1, not 7 - 2.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3NuintDivRemWrong.Rest(7, 2)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3NuintDivRemWrong
{
    public static nuint Rest(nuint a, nuint b)
    {
        Spec.Requires(b > 0 && a >= b, "A real division.");
        Spec.Ensures<nuint>(r => r == a - b, "The remainder is the difference.");
        return Math.DivRem(a, b).Remainder;
    }
}
