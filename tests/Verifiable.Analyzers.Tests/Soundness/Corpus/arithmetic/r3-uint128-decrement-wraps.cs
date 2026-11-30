// UInt128 -- wraps from zero to UInt128.MaxValue under [UncheckedArithmetic].
// @expect: rejected
// @witness: Corpus.Arithmetic.R3UInt128Dec.Prev(System.UInt128.Zero)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
[UncheckedArithmetic]
public static class R3UInt128Dec
{
    public static UInt128 Prev(UInt128 x)
    {
        Spec.Ensures<UInt128>(r => r < UInt128.MaxValue, "Below the top.");
        x--;
        return x;
    }
}
