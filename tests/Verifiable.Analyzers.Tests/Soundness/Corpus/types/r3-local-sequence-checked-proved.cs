// Items that came in as parameters keep their [Invariant], so a list built from them, read back, still has valid items.
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record R3LPAccount(int Balance)
{
    [Invariant("A balance is never negative.")]
    public bool NonNegative() => Balance >= 0;
}

[Verifiable]
public static class R3LocalSeqOk
{
    public static int ReadParam(ImmutableList<R3LPAccount> xs, int i)
    {
        Spec.Requires(i >= 0 && i < xs.Count, "In range.");
        Spec.Ensures<int>(r => r >= 0, "Non-negative.");
        return xs[i].Balance;
    }

    public static int ReadBuilt(R3LPAccount a)
    {
        Spec.Ensures<int>(r => r >= 0, "Non-negative.");
        var xs = ImmutableList<R3LPAccount>.Empty.Add(a);
        return xs[0].Balance;
    }

    public static int ReadChecked(int x)
    {
        Spec.Requires(x >= 0, "Non-negative.");
        Spec.Ensures<int>(r => r >= 0, "Non-negative.");
        var xs = ImmutableList.Create(new R3LPAccount(x));
        return xs[0].Balance;
    }
}
