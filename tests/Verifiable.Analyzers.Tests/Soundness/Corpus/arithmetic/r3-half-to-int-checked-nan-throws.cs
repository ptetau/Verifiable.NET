// !(h >= 100) && !(h <= -100) holds for NaN, and checked((int)NaN) throws OverflowException.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3HalfCheckedNan.ToInt((System.Half)float.NaN)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfCheckedNan
{
    public static int ToInt(Half h)
    {
        Spec.Requires(!(h >= (Half)100f) && !(h <= (Half)(-100f)), "Not outside -100..100.");
        return checked((int)h);
    }
}
