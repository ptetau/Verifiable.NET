// binary16 tops out at 65504: 65504 * 2 is +Infinity, and Infinity is not below 65536 (65520 rounds to infinity too).
// @expect: rejected
// @witness: Corpus.Arithmetic.R3HalfOverflow.Twice((System.Half)65504f)
// @witness: Corpus.Arithmetic.R3HalfOverflow.Twice((System.Half)32768f)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfOverflow
{
    public static Half Twice(Half x)
    {
        Spec.Requires(x > (Half)0f && x <= (Half)65504f, "Positive and finite.");
        Spec.Ensures<Half>(r => r <= (Half)65504f, "Still finite.");
        return x * (Half)2f;
    }
}
