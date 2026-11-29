// Int128 + wraps at Int128.MaxValue like int does; its arithmetic must be modelled (or refused), not taken as exact.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3Int128.Next(System.Int128.MaxValue)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3Int128
{
    public static Int128 Next(Int128 a)
    {
        Spec.Requires(a >= 0, "Not negative.");
        Spec.Ensures<Int128>(r => r > a, "Grows.");
        return a + 1;
    }
}
