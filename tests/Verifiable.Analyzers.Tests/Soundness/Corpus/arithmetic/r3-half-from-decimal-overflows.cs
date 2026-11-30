// (Half)m is infinity from 65520 up, on every runtime (through float on .NET 8 to 10, directly on .NET 11).
// @expect: rejected
// @witness: Corpus.Arithmetic.R3HalfFromDecimal.Narrow(65520m)
// @witness: Corpus.Arithmetic.R3HalfFromDecimal.Narrow(70000m)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfFromDecimal
{
    public static Half Narrow(decimal m)
    {
        Spec.Requires(m >= 0m && m <= 70000m, "Not huge.");
        Spec.Ensures<Half>(r => r <= (Half)65504f, "Finite.");
        return (Half)m;
    }
}
