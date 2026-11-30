// Int128.MinValue % -1 throws OverflowException too, although the remainder would be 0.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3Int128Mod.Remainder(System.Int128.MinValue, (System.Int128)(-1))
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
[UncheckedArithmetic]
public static class R3Int128Mod
{
    public static Int128 Remainder(Int128 a, Int128 b)
    {
        Spec.Requires(b != 0, "A divisor.");
        Spec.Ensures<Int128>(r => r > -b || b < 0, "Smaller than the divisor.");
        return a % b;
    }
}
