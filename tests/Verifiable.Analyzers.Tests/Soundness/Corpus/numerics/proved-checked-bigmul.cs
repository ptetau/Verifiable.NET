// A correct program under [CheckedArithmetic]: BigMul of ints is the long product, and the halves of a long product recombine
// (the low half is the wrapped product; the high half of a * 1 is the sign of a).
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
[CheckedArithmetic]
public static class CheckedBigMul
{
    public static long OfInts(int a, int b)
    {
        Spec.Ensures<long>(r => r == unchecked((long)a * b), "The product of two ints fits a long.");
        return Math.BigMul(a, b);
    }

    public static long Low(long a, long b)
    {
        Spec.Ensures<long>(r => r == unchecked(a * b), "The low half is the wrapped product.");
        var high = Math.BigMul(a, b, out var low);
        return low;
    }

    public static long HighTimesOne(long a)
    {
        Spec.Ensures<long>(r => r == (a < 0 ? -1L : 0L), "The high half of a * 1 is the sign extension of a.");
        return Math.BigMul(a, 1L, out var low);
    }
}
