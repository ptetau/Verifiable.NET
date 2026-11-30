// What holds of nint.MaxValue and nint.Size at both widths.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3NintMaxValueBounds
{
    public static nint Top()
    {
        Spec.Ensures<nint>(r => r >= int.MaxValue && r <= long.MaxValue, "32 or 64 bits.");
        return nint.MaxValue;
    }

    public static bool SizeMatches()
    {
        Spec.Ensures<bool>(r => r, "8 bytes exactly when the maximum is long.MaxValue.");
        return (nint.Size == 8) == (nint.MaxValue == long.MaxValue);
    }
}
