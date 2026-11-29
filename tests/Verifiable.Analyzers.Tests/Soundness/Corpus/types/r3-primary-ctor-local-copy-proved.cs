// Zero reads x only through a local copy; the box keeps x as a field, so the method is checked and proved.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public readonly struct R3PpBox(int x)
{
    public int Zero()
    {
        Spec.Ensures(Spec.Result<int>() == 0, "A value minus itself.");
        int copy = x;
        return copy - copy;
    }
}

[Verifiable]
public static class R3PrimaryZero
{
    public static int Make(int a)
    {
        Spec.Ensures<int>(r => r == 0, "The box gives zero.");
        return new R3PpBox(a).Zero();
    }
}
