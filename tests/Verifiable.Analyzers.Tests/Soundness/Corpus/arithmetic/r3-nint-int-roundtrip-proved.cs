// An int converted to nint and back is the same int at both widths.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3NintRoundTrip
{
    public static int RoundTrip(int a)
    {
        Spec.Ensures<int>(r => r == a, "The same int.");
        nint n = a;
        return checked((int)n);
    }

    public static long Widen(nint a)
    {
        Spec.Ensures<long>(r => r >= nint.MinValue && r <= nint.MaxValue, "In the range of the process.");
        return a;
    }
}
