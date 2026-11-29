// A struct's default Equals compares the fields in place: swapping them gives a different value unless they are equal.
// @expect: rejected
// @witness: Corpus.Types.StructDefaultEqualsWrong.Swapped(1, 2)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public readonly struct SdwPoint
{
    public readonly int X;
    public readonly int Y;

    public SdwPoint(int x, int y)
    {
        X = x;
        Y = y;
    }
}

[Verifiable]
public static class StructDefaultEqualsWrong
{
    public static bool Swapped(int x, int y)
    {
        Spec.Ensures<bool>(r => r, "Claims the order of the fields does not matter.");
        return new SdwPoint(x, y).Equals(new SdwPoint(y, x));
    }
}
