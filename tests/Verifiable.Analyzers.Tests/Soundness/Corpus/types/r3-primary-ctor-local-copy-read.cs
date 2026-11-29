// Get reads x through a local copy, so x is a field of the box; it must not be confused with the caller's own x.
// @expect: rejected
// @witness: Corpus.Types.R3PrimaryRead.Make(1)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public readonly struct R3PrBox(int x)
{
    public int Get()
    {
        Spec.Ensures(Spec.Result<int>() == x, "Returns the x it was built with.");
        int copy = x;
        return copy;
    }
}

[Verifiable]
public static class R3PrimaryRead
{
    public static int Make(int x)
    {
        Spec.Ensures<int>(r => r == x, "Wrongly claims the caller's x.");
        return new R3PrBox(5).Get();
    }
}
