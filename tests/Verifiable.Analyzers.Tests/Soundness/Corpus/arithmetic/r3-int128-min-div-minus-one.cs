// Int128.MinValue / -1 throws OverflowException even in unchecked code, as int's does.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3Int128Div.Quotient(System.Int128.MinValue, (System.Int128)(-1))
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
[UncheckedArithmetic]
public static class R3Int128Div
{
    public static Int128 Quotient(Int128 a, Int128 b)
    {
        Spec.Requires(b != 0, "A divisor.");
        return a / b;
    }
}
