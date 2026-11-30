// A correct program: below 2048 in size the spacing is at most 1, so h-- gives something smaller (not always h - 1 exactly: -1.1669921875 - 1 rounds to -2.16796875), and h += 0.5 does not shrink h.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfDecrement
{
    public static Half Down(Half h)
    {
        Spec.Requires(h >= (Half)(-1000f) && h <= (Half)1000f, "Small.");
        Spec.Ensures<Half>(r => r < h, "Smaller.");
        h--;
        return h;
    }

    public static Half Accumulate(Half h)
    {
        Spec.Requires(h >= (Half)0f && h <= (Half)100f, "Small.");
        Spec.Ensures<Half>(r => r >= h, "Grows.");
        h += (Half)0.5f;
        return h;
    }
}
