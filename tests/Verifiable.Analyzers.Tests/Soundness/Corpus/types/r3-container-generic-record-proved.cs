// A valid account inside a generic record may be passed to a callee that relies on its [Invariant].
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record R3GOkAccount(int Balance)
{
    [Invariant("A balance is never negative.")]
    public bool NonNegative() => Balance >= 0;
}

public sealed record R3GOkBox<T>(T Item);

[Verifiable]
public static class R3GenBoxOk
{
    public static int Use(R3GOkBox<R3GOkAccount> b)
    {
        Spec.Ensures<int>(r => r >= 0, "A valid account has a non-negative balance.");
        var a = b.Item;
        var bal = a.Balance;
        return bal;
    }

    public static int Caller(int x)
    {
        Spec.Requires(x >= 0, "Not negative.");
        Spec.Ensures<int>(r => r >= 0, "Still non-negative.");
        return Use(new R3GOkBox<R3GOkAccount>(new R3GOkAccount(x)));
    }
}
