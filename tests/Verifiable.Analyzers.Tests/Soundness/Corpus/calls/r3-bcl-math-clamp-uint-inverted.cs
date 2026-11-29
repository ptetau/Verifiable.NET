// Math.Clamp(v, min, max) on uint throws ArgumentException when min > max.
// @expect: rejected
// @witness: Corpus.Calls.BclMathClampUInt.Clamp(5u, 10u, 0u)
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclMathClampUInt
{
    public static uint Clamp(uint v, uint lo, uint hi)
    {
        Spec.Ensures<uint>(r => true, "Returns.");
        return Math.Clamp(v, lo, hi);
    }
}
