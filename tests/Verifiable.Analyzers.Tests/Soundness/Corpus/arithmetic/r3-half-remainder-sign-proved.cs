// A correct program: h % 3 is fmod, exact, with the sign of h, so for 0 <= h <= 1000 it is in [0, 3).
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfRemainder
{
    public static Half Rem(Half h)
    {
        Spec.Requires(h >= (Half)0f && h <= (Half)1000f, "Small and not negative.");
        Spec.Ensures<Half>(r => r >= (Half)0f && r < (Half)3f, "In [0, 3).");
        return h % (Half)3f;
    }
}
