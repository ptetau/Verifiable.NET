// A correct program under [CheckedArithmetic] (int and long are bit-vectors): rotating left and right by the same count undoes it,
// the offset counts modulo the width, and a negative offset rotates the other way.
// @expect: proved
using System.Numerics;
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
[CheckedArithmetic]
public static class RotateChecked
{
    public static int RoundTrip(int x, int k)
    {
        Spec.Ensures<int>(r => r == x, "Rotating back restores the value.");
        return int.RotateRight(int.RotateLeft(x, k), k);
    }

    public static long RoundTripLong(long x, int k)
    {
        Spec.Ensures<long>(r => r == x, "Rotating back restores the value.");
        return long.RotateLeft(long.RotateRight(x, k), k);
    }

    public static bool Modulo(int x, int k)
    {
        Spec.Requires(k > -1000 && k < 1000, "Small offsets: no overflow in k + 32 and -k.");
        Spec.Ensures<bool>(r => r, "The offset counts modulo 32, and a negative one goes the other way.");
        return int.RotateLeft(x, k + 32) == int.RotateLeft(x, k) && int.RotateLeft(x, -k) == int.RotateRight(x, k);
    }
}
