// checked((UInt128)h) throws for every negative Half but -0, even -0.5 (whose truncation, 0, would fit): the runtime checks the value, not its truncation.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3HalfToUInt128.Wide((System.Half)(-0.5f))
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfToUInt128
{
    public static UInt128 Wide(Half h)
    {
        Spec.Requires(h > (Half)(-1f) && h < (Half)1000f, "Truncates into 0..999.");
        return checked((UInt128)h);
    }
}
