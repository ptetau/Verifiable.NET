// An account that breaks its [Invariant] travels to a callee in a set; the callee relies on every member keeping it.
// @expect: rejected
// @witness: Corpus.Types.R3SetArg.Caller(-1)
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record R3HAccount(int Balance)
{
    [Invariant("A balance is never negative.")]
    public bool NonNegative() => Balance >= 0;
}

[Verifiable]
public static class R3SetArg
{
    public static bool Use(ImmutableHashSet<R3HAccount> s)
    {
        Spec.Ensures<bool>(r => r, "Every member is valid.");
        return s.All(a => a.Balance >= 0);
    }

    public static bool Caller(int x)
    {
        Spec.Ensures<bool>(r => r, "Still all valid.");
        return Use(ImmutableHashSet<R3HAccount>.Empty.Add(new R3HAccount(x)));
    }
}
