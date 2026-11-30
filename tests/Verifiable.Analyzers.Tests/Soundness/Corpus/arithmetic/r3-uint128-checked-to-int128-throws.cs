// checked((Int128)u) throws OverflowException for a UInt128 of 2^127 or more.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3UInt128ToInt128.Signed(System.UInt128.MaxValue)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3UInt128ToInt128
{
    public static Int128 Signed(UInt128 u) => checked((Int128)u);
}
