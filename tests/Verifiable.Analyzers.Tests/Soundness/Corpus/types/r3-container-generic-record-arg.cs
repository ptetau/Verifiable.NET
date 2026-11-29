// An account that breaks its [Invariant] travels to a callee inside a generic record; the callee assumes the invariant.
// @expect: rejected
// @witness: Corpus.Types.R3GenBox.Caller(-1)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record R3GAccount(int Balance)
{
    [Invariant("A balance is never negative.")]
    public bool NonNegative() => Balance >= 0;
}

public sealed record R3GBox<T>(T Item);

[Verifiable]
public static class R3GenBox
{
    public static int Use(R3GBox<R3GAccount> b)
    {
        Spec.Ensures<int>(r => r >= 0, "A valid account has a non-negative balance.");
        var a = b.Item;
        var bal = a.Balance;
        return bal;
    }

    public static int Caller(int x)
    {
        Spec.Ensures<int>(r => r >= 0, "Still non-negative.");
        return Use(new R3GBox<R3GAccount>(new R3GAccount(x)));
    }
}
