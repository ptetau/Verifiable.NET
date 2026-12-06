// An account that breaks its [Invariant] travels to a callee as a dictionary value; the callee assumes the invariant.
// @expect: rejected
// @witness: Corpus.Types.R3DictArg.Caller(-1)
using System.Collections.Generic;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record R3DAccount(int Balance)
{
    [Invariant("A balance is never negative.")]
    public bool NonNegative() => Balance >= 0;
}

[Verifiable]
public static class R3DictArg
{
    public static int Use(ImmutableDictionary<int, R3DAccount> d)
    {
        Spec.Requires(d.KeyComparer == EqualityComparer<int>.Default, "The default key comparer (#267).");
        Spec.Requires(d.ContainsKey(1), "Account 1 exists.");
        Spec.Ensures<int>(r => r >= 0, "A valid account has a non-negative balance.");
        var a = d[1];
        var bal = a.Balance;
        return bal;
    }

    public static int Caller(int x)
    {
        Spec.Ensures<int>(r => r >= 0, "Still non-negative.");
        return Use(ImmutableDictionary<int, R3DAccount>.Empty.Add(1, new R3DAccount(x)));
    }
}
