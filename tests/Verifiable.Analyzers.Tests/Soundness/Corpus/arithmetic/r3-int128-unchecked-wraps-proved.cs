// A correct program: under [UncheckedArithmetic] Int128 and UInt128 wrap modulo 2^128, and the contracts say so.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
[UncheckedArithmetic]
public static class R3Int128WrapOk
{
    public static Int128 Next(Int128 x)
    {
        Spec.Ensures<Int128>(r => (x == Int128.MaxValue && r == Int128.MinValue) || r == x + 1, "Wraps at the top.");
        return x + 1;
    }

    public static UInt128 Prev(UInt128 x)
    {
        Spec.Ensures<UInt128>(r => (x == UInt128.Zero && r == UInt128.MaxValue) || r == x - 1, "Wraps at zero.");
        return x - 1;
    }

    public static Int128 Negate(Int128 x)
    {
        Spec.Ensures<Int128>(r => (x == Int128.MinValue && r == Int128.MinValue) || r + x == 0, "-MinValue is MinValue.");
        return -x;
    }

    public static UInt128 Twice(UInt128 x)
    {
        Spec.Requires(x == UInt128.MaxValue, "The top.");
        Spec.Ensures<UInt128>(r => r == UInt128.MaxValue - 1, "Drops the carry.");
        return x * 2;
    }
}
