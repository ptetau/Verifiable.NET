// BcThis's one-argument constructor chains to the two-argument one with y = 0, which that constructor rules out.
// @expect: rejected
// @witness: Corpus.Types.BaseCallThis.Make(3)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record BcThis
{
    public int X { get; }
    public int Y { get; }

    public BcThis(int x, int y)
    {
        Spec.Requires(y > 0, "Y must be positive.");
        X = x;
        Y = y;
    }

    public BcThis(int x) : this(x, 0)
    {
    }
}

public static class BaseCallThis
{
    public static int Make(int x)
    {
        return new BcThis(x).Y;
    }
}
