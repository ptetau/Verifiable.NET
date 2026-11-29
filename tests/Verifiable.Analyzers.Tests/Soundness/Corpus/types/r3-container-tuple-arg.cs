// An account that breaks its [Invariant] travels to a callee inside a tuple; the callee assumes the invariant.
// @expect: rejected
// @witness: Corpus.Types.R3TupArg.Caller(-1)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record R3TAccount(int Balance)
{
    [Invariant("A balance is never negative.")]
    public bool NonNegative() => Balance >= 0;
}

[Verifiable]
public static class R3TupArg
{
    public static int Use((R3TAccount Acc, int N) t)
    {
        Spec.Ensures<int>(r => r >= 0, "A valid account has a non-negative balance.");
        var a = t.Acc;
        var bal = a.Balance;
        return bal;
    }

    public static int Caller(int x)
    {
        Spec.Ensures<int>(r => r >= 0, "Still non-negative.");
        return Use((new R3TAccount(x), 0));
    }
}
