// (long)x of an Int128 keeps the low 64 bits, so a value past long.MaxValue comes back negative.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3Int128ToLong.Low((System.Int128)long.MaxValue + 1)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3Int128ToLong
{
    public static long Low(Int128 x)
    {
        Spec.Requires(x >= 0, "Not negative.");
        Spec.Ensures<long>(r => r >= 0, "Still not negative.");
        return (long)x;
    }
}
