// An Int128 converts to Half rounded once, and from 65520 up that is infinity: a non-negative Int128 does not always give a finite Half.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3HalfFromInt128.Narrow((System.Int128)65520)
// @witness: Corpus.Arithmetic.R3HalfFromInt128.Narrow(System.Int128.MaxValue)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfFromInt128
{
    public static Half Narrow(Int128 x)
    {
        Spec.Requires(x >= 0, "Not negative.");
        Spec.Ensures<Half>(r => r <= (Half)65504f, "Finite.");
        return (Half)x;
    }
}
