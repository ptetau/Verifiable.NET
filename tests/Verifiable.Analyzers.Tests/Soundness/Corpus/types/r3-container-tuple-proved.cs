// A tuple holding a valid account, passed on as it came or built from a valid account, keeps the [Invariant].
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record R3TOkAccount(int Balance)
{
    [Invariant("A balance is never negative.")]
    public bool NonNegative() => Balance >= 0;
}

[Verifiable]
public static class R3TupOk
{
    public static int Use((R3TOkAccount Acc, int N) t)
    {
        Spec.Ensures<int>(r => r >= 0, "A valid account has a non-negative balance.");
        var a = t.Acc;
        var bal = a.Balance;
        return bal;
    }

    public static int PassOn((R3TOkAccount Acc, int N) t)
    {
        Spec.Ensures<int>(r => r >= 0, "Still non-negative.");
        return Use(t);
    }

    public static int Build(int x, int n)
    {
        Spec.Requires(x >= 0, "Not negative.");
        Spec.Ensures<int>(r => r >= 0, "Still non-negative.");
        return Use((new R3TOkAccount(x), n));
    }
}
