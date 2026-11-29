// A list built here holds an account that breaks its [Invariant]; an item read by foreach must not be assumed to keep it.
// @expect: rejected
// @witness: Corpus.Types.R3LocalForeach.Read(-1)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record R3LFAccount(int Balance)
{
    [Invariant("A balance is never negative.")]
    public bool NonNegative() => Balance >= 0;
}

[Verifiable]
public static class R3LocalForeach
{
    public static int Read(int x)
    {
        Spec.Ensures<int>(r => r >= 0, "Non-negative.");
        ImmutableList<R3LFAccount> xs = [new R3LFAccount(x)];
        var last = 0;
        foreach (var a in xs)
        {
            Spec.LoopInvariant(last >= 0, "Every balance seen is non-negative.");
            last = a.Balance;
        }
        return last;
    }
}
