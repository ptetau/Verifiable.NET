// A correct program: unlike ==, double.Equals says NaN equals NaN, and -0.0 equals 0.0; CompareTo puts NaN equal to itself.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3DoubleEquals
{
    public static bool Same(double x)
    {
        Spec.Ensures<bool>(r => r == true, "Equals is reflexive.");
        return x.Equals(x);
    }

    public static bool ZeroEquals(double x)
    {
        Spec.Requires(x == 0.0, "Zero, of either sign.");
        Spec.Ensures<bool>(r => r == true, "Both zeros are Equal.");
        return x.Equals(0.0);
    }

    public static int Compare(double x)
    {
        Spec.Ensures<int>(r => r == 0, "A value compares equal to itself.");
        return x.CompareTo(x);
    }
}
