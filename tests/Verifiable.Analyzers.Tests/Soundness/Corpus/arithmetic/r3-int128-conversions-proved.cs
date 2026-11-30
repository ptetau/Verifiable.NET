// A correct program: narrowing keeps the low bits, a negative int becomes 2^128 - 1 as a UInt128, and a checked
// conversion that fits keeps the value.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3Int128ConversionsOk
{
    public static byte LowByte(Int128 x)
    {
        Spec.Ensures<byte>(r => r == (byte)(x & 255), "The low eight bits.");
        return (byte)x;
    }

    public static UInt128 Bits(int i)
    {
        Spec.Ensures<UInt128>(r => i >= 0 ? r == (UInt128)(uint)i : r > ulong.MaxValue, "Sign-extended to 128 bits.");
        return (UInt128)i;
    }

    public static long Fits(Int128 x)
    {
        Spec.Requires(x >= long.MinValue && x <= long.MaxValue, "Within long.");
        Spec.Ensures<long>(r => r == x, "The same value.");
        return checked((long)x);
    }

    public static Int128 Wide(ulong a, long b)
    {
        Spec.Ensures<Int128>(r => r == (Int128)a - b, "Exact.");
        return (Int128)a - b;
    }
}
