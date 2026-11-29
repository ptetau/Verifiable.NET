// CtorKeeps relies on its base constructor's postcondition X == x, and on a chained constructor's X == x && Y == y.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record CtorKeepBase
{
    public int X { get; }

    public CtorKeepBase(int x)
    {
        Spec.Requires(x > 0 && x < 1000, "A small positive value.");
        Spec.Ensures(X == x, "X is x.");
        X = x;
    }
}

[Verifiable]
public sealed record CtorKeeps : CtorKeepBase
{
    public int Y { get; }

    public CtorKeeps(int x, int y) : base(x)
    {
        Spec.Requires(x > 0 && x < 1000, "A small positive value.");
        Spec.Ensures(X == x && Y == y, "Both values are kept.");
        Y = y;
    }

    public CtorKeeps(int x) : this(x, x)
    {
        Spec.Requires(x > 0 && x < 1000, "A small positive value.");
        Spec.Ensures(X == Y, "Both values are the same.");
    }
}
