// A correct program: BigMul is the exact product, and its out forms split it into the low and the high half.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class BigMulFacts
{
    public static long OfInts(int a, int b)
    {
        Spec.Ensures<long>(r => r == (long)a * b, "The product does not overflow a long.");
        return Math.BigMul(a, b);
    }

    public static ulong OfUInts(uint a, uint b)
    {
        Spec.Ensures<ulong>(r => r == (ulong)a * b, "The product does not overflow a ulong.");
        return Math.BigMul(a, b);
    }

    public static ulong LowHalf(ulong a, ulong b)
    {
        Spec.Ensures<ulong>(r => r == unchecked(a * b), "The low half is the wrapped product.");
        var high = Math.BigMul(a, b, out var low);
        return low;
    }

    public static ulong HighOfSmall(ulong a, ulong b)
    {
        Spec.Requires(a <= uint.MaxValue && b <= uint.MaxValue, "Small operands.");
        Spec.Ensures<ulong>(r => r == 0UL, "The product fits in 64 bits.");
        return Math.BigMul(a, b, out var low);
    }

    public static long SignedHigh(long a)
    {
        Spec.Requires(a < 0, "Negative.");
        Spec.Ensures<long>(r => r == -1L, "A negative product has the high half -1 when it fits in 64 bits.");
        return Math.BigMul(a, 1L, out var low);
    }
}
