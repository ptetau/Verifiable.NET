// h++ adds 1 with rounding: from 2048 up a Half does not change when 1 is added, so a counter kept in a Half stops counting.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3HalfIncrement.Bump((System.Half)2048f)
// @witness: Corpus.Arithmetic.R3HalfIncrement.Bump((System.Half)4096f)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfIncrement
{
    public static Half Bump(Half h)
    {
        Spec.Requires(h >= (Half)0f && h < (Half)65504f, "Finite, not negative.");
        Spec.Ensures<Half>(r => r != h, "Counting changes it.");
        h++;
        return h;
    }
}
