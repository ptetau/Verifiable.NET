// & of two negative Int128 values keeps the sign bit, so the result is negative.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3Int128And.Both((System.Int128)(-1), (System.Int128)(-2))
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3Int128And
{
    public static Int128 Both(Int128 a, Int128 b)
    {
        Spec.Ensures<Int128>(r => r >= 0, "Masking never goes negative.");
        return a & b;
    }
}
