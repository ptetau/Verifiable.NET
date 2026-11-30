// A correct program: Int128 and UInt128 comparisons, Equals and & | over all 128 bits.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3Int128BitsOk
{
    public static Int128 Max(Int128 a, Int128 b)
    {
        Spec.Ensures<Int128>(r => r >= a && r >= b && (r.Equals(a) || r.Equals(b)), "The larger one.");
        return a > b ? a : b;
    }

    public static Int128 Low(Int128 x)
    {
        Spec.Ensures<Int128>(r => r >= 0 && r <= 255, "The low byte.");
        return x & 255;
    }

    public static bool Negative(Int128 x)
    {
        Spec.Ensures<bool>(r => r == (x < 0), "The top bit is the sign.");
        return (x & Int128.MinValue) != 0;
    }

    public static UInt128 Set(UInt128 x)
    {
        Spec.Ensures<UInt128>(r => r >= x && r % 2 == 1, "The low bit set.");
        return x | 1;
    }
}
