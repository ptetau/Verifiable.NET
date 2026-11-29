// A correct program: x % 3.0 is exact (fmod) and has the sign of x, so for 0 <= x it is in [0, 3).
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3DoubleRemainder
{
    public static double Rem(double x)
    {
        Spec.Requires(x >= 0.0 && x <= 1000.0, "Small and not negative.");
        Spec.Ensures<double>(r => r >= 0.0 && r < 3.0, "In [0, 3).");
        return x % 3.0;
    }
}
