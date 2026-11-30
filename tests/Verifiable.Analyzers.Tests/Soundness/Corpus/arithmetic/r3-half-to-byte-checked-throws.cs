// checked((byte)h) throws for h <= -1: the truncation must be in 0..255 (-0.5 truncates to 0 and is fine, -1 is not).
// @expect: rejected
// @witness: Corpus.Arithmetic.R3HalfCheckedByte.ToByte((System.Half)(-1f))
// @witness: Corpus.Arithmetic.R3HalfCheckedByte.ToByte((System.Half)(-1.5f))
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfCheckedByte
{
    public static int ToByte(Half h)
    {
        Spec.Requires(h < (Half)256f && h > (Half)(-2f), "Small.");
        return checked((byte)h);
    }
}
