// A correct program: (Half)d rounds the double once, to nearest, ties to even: just above the tie next to 1 rounds up, the tie itself to even.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfFromDoubleDirect
{
    public static Half Above()
    {
        Spec.Ensures<Half>(r => r == (Half)1.0009765625, "Rounded up, not to the float tie.");
        return (Half)1.0004882812500004;
    }

    public static Half Tie()
    {
        Spec.Ensures<Half>(r => r == (Half)1f, "The tie goes to even.");
        return (Half)1.00048828125;
    }

    public static Half Widened(float f)
    {
        Spec.Requires(f >= -100f && f <= 100f, "Small.");
        Spec.Ensures<Half>(r => (float)r - f <= 0.03125f && f - (float)r <= 0.03125f, "Within half a unit (2^-6 at 64..128).");
        return (Half)f;
    }
}
