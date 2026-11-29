// A receiver built with arguments that keep the [Invariant] may call an instance method that relies on it.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record R3RcvOkAccount(int Balance)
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
public static class R3RcvOk
{
    public static int Caller(int x)
    {
        Spec.Requires(x >= 0, "Non-negative.");
        Spec.Ensures<int>(r => r >= 0, "Still non-negative.");
        return new R3RcvOkAccount(x).ReadBalance();
    }
}
