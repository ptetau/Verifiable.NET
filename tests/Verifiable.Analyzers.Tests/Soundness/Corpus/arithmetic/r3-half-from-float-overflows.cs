// (Half)f is infinity from 65520 up (the tie of 65504 and 2^16 rounds to even), so a float below 70000 can still give an infinite Half.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3HalfFromFloat.Narrow(65520f)
// @witness: Corpus.Arithmetic.R3HalfFromFloat.Narrow(65536f)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfFromFloat
{
    public static Half Narrow(float f)
    {
        Spec.Requires(f >= 0f && f < 70000f, "Not huge.");
        Spec.Ensures<Half>(r => r <= (Half)65504f, "Finite.");
        return (Half)f;
    }
}
