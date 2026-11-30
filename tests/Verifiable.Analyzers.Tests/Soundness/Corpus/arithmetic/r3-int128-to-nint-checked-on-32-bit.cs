// checked((nint)x) of an Int128 that fits long never throws in a 64-bit process, but does in a 32-bit one, where an AnyCPU
// assembly also runs (the operator checks the range of the process's nint).
// @expect: rejected
// @no-witness: wrong only in a 32-bit process, where (nint)(Int128)(int.MaxValue + 1L) throws; the corpus runs 64-bit
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3Int128ToNint32
{
    public static nint Native(Int128 x)
    {
        Spec.Requires(x >= long.MinValue && x <= long.MaxValue, "Fits long.");
        return checked((nint)x);
    }
}
