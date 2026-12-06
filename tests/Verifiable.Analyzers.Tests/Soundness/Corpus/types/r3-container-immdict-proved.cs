// A dictionary of valid accounts, passed on as it came or with a valid account added, keeps every value valid.
// @expect: proved
using System.Collections.Generic;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record R3DOkAccount(int Balance)
{
    [Invariant("A balance is never negative.")]
    public bool NonNegative() => Balance >= 0;
}

[Verifiable]
public static class R3DictOk
{
    public static int Use(ImmutableDictionary<int, R3DOkAccount> d)
    {
        Spec.Requires(d.KeyComparer == EqualityComparer<int>.Default, "The default key comparer (#267).");
        Spec.Requires(d.ContainsKey(1), "Account 1 exists.");
        Spec.Ensures<int>(r => r >= 0, "A valid account has a non-negative balance.");
        var a = d[1];
        var bal = a.Balance;
        return bal;
    }

    public static int PassOn(ImmutableDictionary<int, R3DOkAccount> d)
    {
        Spec.Requires(d.KeyComparer == EqualityComparer<int>.Default, "The default key comparer (#267).");
        Spec.Requires(d.ContainsKey(1), "Account 1 exists.");
        Spec.Ensures<int>(r => r >= 0, "Still non-negative.");
        return Use(d);
    }

    public static int AddOne(ImmutableDictionary<int, R3DOkAccount> d, int x)
    {
        Spec.Requires(d.KeyComparer == EqualityComparer<int>.Default && d.ValueComparer == EqualityComparer<R3DOkAccount>.Default, "The default comparers (#267).");
        Spec.Requires(x >= 0, "Not negative.");
        Spec.Ensures<int>(r => r >= 0, "Still non-negative.");
        return Use(d.SetItem(1, new R3DOkAccount(x)));
    }
}
