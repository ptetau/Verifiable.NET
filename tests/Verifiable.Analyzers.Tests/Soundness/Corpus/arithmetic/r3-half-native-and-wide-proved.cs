// A correct program: checked((nuint)h) truncates and accepts -1 < h (unlike UInt128); a small nint or Int128 converts to Half within range; a finite Half fits Int128.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfNativeWide
{
    public static nuint ToNuint(Half h)
    {
        Spec.Requires(h > (Half)(-1f) && h <= (Half)65504f, "Truncates into nuint.");
        Spec.Ensures<nuint>(r => r <= 65504, "At most 65504.");
        return checked((nuint)h);
    }

    public static Half FromNint(nint n)
    {
        Spec.Requires(n >= -1000 && n <= 1000, "Small.");
        Spec.Ensures<Half>(r => r >= (Half)(-1000f) && r <= (Half)1000f, "In range.");
        return (Half)n;
    }

    public static Int128 ToInt128(Half h)
    {
        Spec.Requires(h == h && h >= (Half)(-65504f) && h <= (Half)65504f, "Finite.");
        Spec.Ensures<Int128>(r => r >= -65504 && r <= 65504, "Truncated.");
        return checked((Int128)h);
    }
}
