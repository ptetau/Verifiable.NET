// Int128 * wraps modulo 2^128 under [UncheckedArithmetic], so doubling a non-negative value can make it negative.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3Int128Mul.Double(System.Int128.MaxValue)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
[UncheckedArithmetic]
public static class R3Int128Mul
{
    public static Int128 Double(Int128 x)
    {
        Spec.Requires(x >= 0, "Not negative.");
        Spec.Ensures<Int128>(r => r >= x, "Doubling does not shrink.");
        return x * 2;
    }
}
