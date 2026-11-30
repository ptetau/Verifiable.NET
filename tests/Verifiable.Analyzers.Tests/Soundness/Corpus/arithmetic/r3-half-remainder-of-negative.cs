// h % 3 has the sign of h: for a negative h it is not in [0, 3).
// @expect: rejected
// @witness: Corpus.Arithmetic.R3HalfRemainderSign.Rem((System.Half)(-4f))
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfRemainderSign
{
    public static Half Rem(Half h)
    {
        Spec.Requires(h >= (Half)(-1000f) && h <= (Half)1000f, "Small.");
        Spec.Ensures<Half>(r => r >= (Half)0f, "Not negative.");
        return h % (Half)3f;
    }
}
