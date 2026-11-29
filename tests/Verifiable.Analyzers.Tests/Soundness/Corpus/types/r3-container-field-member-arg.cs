// An account that breaks its [Invariant] travels to a callee in a plain field of a struct; the callee assumes it.
// @expect: rejected
// @witness: Corpus.Types.R3FieldArg.Caller(-1)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record R3FAccount(int Balance)
{
    [Invariant("A balance is never negative.")]
    public bool NonNegative() => Balance >= 0;
}


public struct R3FPlain
{
    public R3FAccount Acc;
}

[Verifiable]
public static class R3FieldArg
{
    public static int Use(R3FPlain h)
    {
        Spec.Ensures<int>(r => r >= 0, "A valid account has a non-negative balance.");
        var a = h.Acc;
        var bal = a.Balance;
        return bal;
    }

    public static int Caller(int x)
    {
        Spec.Ensures<int>(r => r >= 0, "Still non-negative.");
        return Use(new R3FPlain { Acc = new R3FAccount(x) });
    }
}
