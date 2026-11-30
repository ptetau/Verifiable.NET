// A correct program: 65504 + 15 is below the tie 65520 and rounds back to 65504; 65504 + 16 is the tie, which rounds to even: infinity.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfMax
{
    public static Half Add(bool tie)
    {
        Spec.Ensures<Half>(r => tie ? r > (Half)65504f && r == r * (Half)2f : r == (Half)65504f, "Below the tie stays finite; the tie overflows.");
        return (Half)65504f + (tie ? (Half)16f : (Half)15f);
    }
}
