// (decimal)x of an Int128 throws OverflowException past decimal.MaxValue (about 7.9e28, below 2^96).
// @expect: rejected
// @witness: Corpus.Arithmetic.R3Int128ToDecimal.Money(System.Int128.MaxValue)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3Int128ToDecimal
{
    public static decimal Money(Int128 cents)
    {
        Spec.Requires(cents >= 0, "Not negative.");
        return (decimal)cents / 100m;
    }
}
