// -Int128.MinValue is Int128.MinValue when it wraps, so a hand-written absolute value can be negative.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3Int128Abs.Abs(System.Int128.MinValue)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
[UncheckedArithmetic]
public static class R3Int128Abs
{
    public static Int128 Abs(Int128 x)
    {
        Spec.Ensures<Int128>(r => r >= 0, "Not negative.");
        return x < 0 ? -x : x;
    }
}
