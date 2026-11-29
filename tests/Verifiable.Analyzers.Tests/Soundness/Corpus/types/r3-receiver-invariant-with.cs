// `a with { Balance = -100 }` breaks R3RcvAccount's [Invariant], yet calling its instance method assumes `this` keeps it.
// @expect: rejected
// @witness: Corpus.Types.R3RcvWith.Caller(new Corpus.Types.R3RcvAccount(5))
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record R3RcvAccount(int Balance)
{
    [Invariant("A balance is never negative.")]
    public bool NonNegative() => Balance >= 0;

    public int ReadBalance()
    {
        Spec.Ensures<int>(r => r >= 0, "A valid account has a non-negative balance.");
        var b = Balance;
        return b;
    }
}

[Verifiable]
public static class R3RcvWith
{
    public static int Caller(R3RcvAccount a)
    {
        Spec.Ensures<int>(r => r >= 0, "Still non-negative.");
        return (a with { Balance = -100 }).ReadBalance();
    }
}
