// UInt128 - wraps below zero; its arithmetic must be modelled (or refused), not taken as exact.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3UInt128.Prev(System.UInt128.Zero)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3UInt128
{
    public static UInt128 Prev(UInt128 a)
    {
        Spec.Ensures<UInt128>(r => r <= a, "Shrinks.");
        return a - 1;
    }
}
