// x == 0 holds for -0 too, and 1 / -0 is -Infinity, not +Infinity.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3HalfNegativeZero.Reciprocal((System.Half)(-0.0))
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfNegativeZero
{
    public static Half Reciprocal(Half x)
    {
        Spec.Requires(x == (Half)0f, "Zero.");
        Spec.Ensures<Half>(r => r > (Half)0f, "Positive infinity.");
        return (Half)1f / x;
    }
}
