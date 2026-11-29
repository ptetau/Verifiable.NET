// CtorPlusOne's constructor stores x + 1, which is what it promises, and the bound keeps it from overflowing.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record CtorPlusOne
{
    public int X { get; }

    public CtorPlusOne(int x)
    {
        Spec.Requires(x > 0 && x < 1000, "A small positive value.");
        Spec.Ensures(X == x + 1, "X is one more than x.");
        Spec.Ensures<CtorPlusOne>(r => r.X > 1, "X is above one.");
        X = x + 1;
    }
}

[Verifiable]
public static class CtorEnsuresProved
{
    public static int Share(int x)
    {
        Spec.Requires(x > 0 && x < 1000, "A small positive value.");
        Spec.Ensures<int>(r => r >= 0, "A share is not negative.");
        return 100 / (new CtorPlusOne(x).X - 1);
    }
}
