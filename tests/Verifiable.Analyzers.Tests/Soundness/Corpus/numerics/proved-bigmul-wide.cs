// A correct program: the BigMul overloads that return a 128-bit integer are the exact product.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class BigMulWide
{
    public static UInt128 Unsigned(ulong a, ulong b)
    {
        Spec.Ensures<UInt128>(r => r == (UInt128)a * b, "The exact product.");
        return Math.BigMul(a, b);
    }

    public static Int128 Signed(long a, long b)
    {
        Spec.Ensures<Int128>(r => r == (Int128)a * b, "The exact product.");
        return Math.BigMul(a, b);
    }
}
