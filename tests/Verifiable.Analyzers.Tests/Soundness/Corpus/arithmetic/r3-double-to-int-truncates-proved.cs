// A correct program: a double to int conversion truncates toward zero, so anything strictly between -1 and 1 becomes 0.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3DoubleTruncate
{
    public static int Whole(double d)
    {
        Spec.Requires(d > -1.0 && d < 1.0, "Strictly between -1 and 1.");
        Spec.Ensures<int>(r => r == 0, "Truncated to zero.");
        return (int)d;
    }

    public static long WholeChecked(double d)
    {
        Spec.Requires(d >= -1000000.0 && d <= 1000000.0, "Small, and so not NaN.");
        Spec.Ensures<long>(r => r >= -1000000 && r <= 1000000, "Still small.");
        return checked((long)d);
    }
}
