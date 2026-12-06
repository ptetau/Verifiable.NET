// #267: the result of a call is known by the callee's contract, which says nothing of its comparer here; the callee hands back
// the set it was given, comparer and all.
// @expect: rejected
// @witness: Corpus.Collections.ComparerCallResult.Use(Corpus.Collections.ComparerCallResultMake.Parity())
using System.Collections.Generic;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

public sealed class ComparerCallParity : IEqualityComparer<int>
{
    public bool Equals(int a, int b) => a % 2 == b % 2;
    public int GetHashCode(int a) => a % 2;
}

[Unverifiable]
public static class ComparerCallResultMake
{
    public static ImmutableHashSet<int> Parity() => ImmutableHashSet.Create<int>(new ComparerCallParity());
}

[Verifiable]
public static class ComparerCallResult
{
    public static ImmutableHashSet<int> Pass(ImmutableHashSet<int> s)
    {
        Spec.Ensures<ImmutableHashSet<int>>(r => r.Count == s.Count, "The same size.");
        var t = s;
        return t;
    }

    public static bool Use(ImmutableHashSet<int> s)
    {
        Spec.Requires(s.Count == 0, "Empty.");
        Spec.Ensures<bool>(r => !r, "Wrong: the set that comes back keeps the caller's comparer.");
        return Pass(s).Add(1).Contains(3);
    }
}
