// (decimal)h throws OverflowException for the infinities and NaN, and a positive Half can be +Infinity.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3HalfToDecimal.ToDecimal((System.Half)float.PositiveInfinity)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfToDecimal
{
    public static decimal ToDecimal(Half h)
    {
        Spec.Requires(h > (Half)0f, "Positive.");
        return (decimal)h;
    }
}
