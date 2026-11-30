// UInt128 % 0 throws (DivideByZeroException; .NET 8 throws another exception for a dividend of 2^64 or more).
// @expect: rejected
// @witness: Corpus.Arithmetic.R3UInt128ModZero.Remainder((System.UInt128)5, System.UInt128.Zero)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3UInt128ModZero
{
    public static UInt128 Remainder(UInt128 a, UInt128 b)
    {
        Spec.Ensures<UInt128>(r => r <= a, "No bigger than the dividend.");
        return a % b;
    }
}
