// A correct program: the bit utilities of nuint and nint hold at both widths of the process (32 and 64 bits).
// @expect: proved
using System.Numerics;
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class NativeBits
{
    public static int PopCount(nuint x)
    {
        Spec.Ensures<int>(r => r >= 0 && r <= 64, "At most the wider width.");
        return BitOperations.PopCount(x);
    }

    public static int Zero(nuint x)
    {
        Spec.Requires(x == 0, "Zero.");
        Spec.Ensures<int>(r => r == 32 || r == 64, "The width of the process.");
        return BitOperations.TrailingZeroCount(x);
    }

    public static nint Leading(nint x)
    {
        Spec.Requires(x < 0, "Negative.");
        Spec.Ensures<nint>(r => r == 0, "The sign bit is set.");
        return nint.LeadingZeroCount(x);
    }

    public static bool Even(nint x)
    {
        Spec.Ensures<bool>(r => r == (x % 2 == 0), "Bit 0.");
        return nint.IsEvenInteger(x);
    }
}
