// (nint)x of an Int128 keeps the low bits of the process's width, so a value past long comes back negative (in a 64-bit
// process; a 32-bit one keeps even fewer bits).
// @expect: rejected
// @witness: Corpus.Arithmetic.R3Int128ToNint.Native((System.Int128)long.MaxValue + 1)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3Int128ToNint
{
    public static nint Native(Int128 x)
    {
        Spec.Requires(x >= 0, "Not negative.");
        Spec.Ensures<nint>(r => r >= 0, "Still not negative.");
        return (nint)x;
    }
}
