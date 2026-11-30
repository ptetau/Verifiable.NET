// (UInt128)m truncates toward zero, but throws OverflowException for m <= -1 (a value in (-1, 0) is 0).
// @expect: rejected
// @witness: Corpus.Arithmetic.R3UInt128FromDecimal.Whole(-1.5m)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3UInt128FromDecimal
{
    public static UInt128 Whole(decimal m)
    {
        Spec.Requires(m > -2m, "Not far below zero.");
        return (UInt128)m;
    }
}
