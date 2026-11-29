// A local reassigned in a loop to an account that breaks its [Invariant]; the loop head must not assume the local keeps it.
// @expect: rejected
// @witness: Corpus.Types.R3LoopLocal.Read(-1)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record R3LVAccount(int Balance)
{
    [Invariant("A balance is never negative.")]
    public bool NonNegative() => Balance >= 0;
}

[Verifiable]
public static class R3LoopLocal
{
    public static int Read(int x)
    {
        Spec.Ensures<int>(r => r >= 0, "Non-negative.");
        var a = new R3LVAccount(0);
        for (var i = 0; i < 1; i++)
        {
            Spec.LoopInvariant(i >= 0 && i <= 1, "Counts to one.");
            Spec.Decreases(1 - i, "Counts up to one.");
            a = new R3LVAccount(x);
        }
        return a.Balance;
    }
}
