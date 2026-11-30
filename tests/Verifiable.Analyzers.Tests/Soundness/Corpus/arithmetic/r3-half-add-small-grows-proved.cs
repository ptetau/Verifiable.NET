// A correct program: below 2048 in size the spacing of Half values is at most 1, so x + 1 rounds to something bigger than x (not always to x + 1: 31.765625 + 1 is 32.75).
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfAddSmall
{
    public static Half Next(Half x)
    {
        Spec.Requires(x >= (Half)(-1000f) && x <= (Half)1000f, "Small.");
        Spec.Ensures<Half>(r => r > x, "Bigger.");
        return x + (Half)1f;
    }
}
