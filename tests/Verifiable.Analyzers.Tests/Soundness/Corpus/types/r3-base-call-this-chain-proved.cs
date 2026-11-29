// BcThisOk's one-argument constructor requires x > 0 and chains to the two-argument one with y = x, which meets its precondition.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record BcThisOk
{
    public int X { get; }
    public int Y { get; }

    public BcThisOk(int x, int y)
    {
        Spec.Requires(y > 0, "Y must be positive.");
        X = x;
        Y = y;
    }

    public BcThisOk(int x) : this(x, x)
    {
        Spec.Requires(x > 0, "X must be positive.");
    }
}
