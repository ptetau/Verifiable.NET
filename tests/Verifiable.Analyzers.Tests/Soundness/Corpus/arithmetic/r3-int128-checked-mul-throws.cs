// checked(a * b) on Int128 throws OverflowException past the range; two values below 2^64 can still overflow it.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3Int128CheckedMul.Product(ulong.MaxValue, ulong.MaxValue)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3Int128CheckedMul
{
    public static Int128 Product(ulong a, ulong b)
    {
        Spec.Ensures<Int128>(r => r >= 0, "Not negative.");
        return checked((Int128)a * b);
    }
}
