// A correct program: checked((byte)h) truncates toward zero, and does not throw while the truncation is in 0..255 (so for -1 < h < 256); (int)h of a value within int is its truncation.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfTruncate
{
    public static int ToByte(Half h)
    {
        Spec.Requires(h > (Half)(-1f) && h < (Half)256f, "Truncates into 0..255.");
        Spec.Ensures<int>(r => r >= 0 && r <= 255, "A byte.");
        return checked((byte)h);
    }

    public static int ToInt(Half h)
    {
        Spec.Requires(h >= (Half)(-1000f) && h <= (Half)1000f, "Small.");
        Spec.Ensures<int>(r => r >= -1000 && r <= 1000, "Truncated into range.");
        return (int)h;
    }
}
