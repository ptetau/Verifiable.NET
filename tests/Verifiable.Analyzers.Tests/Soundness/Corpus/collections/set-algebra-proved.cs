// A correct program: the set algebra of ImmutableHashSet, at its edges too (the empty set is a subset of every set, and a
// proper subset of every other one).
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SetAlgebraProved
{
    public static int Sizes(int x)
    {
        Spec.Requires(x > 100, "Not one of 1, 2.");
        Spec.Ensures<int>(r => r == 3100, "Union 3, intersection 1, difference 0.");
        var a = ImmutableHashSet<int>.Empty.Add(1).Add(2);
        var b = ImmutableHashSet<int>.Empty.Add(1).Add(2).Add(x);
        return a.Union(b).Count * 1000 + a.Intersect(ImmutableHashSet<int>.Empty.Add(1)).Count * 100 + a.Except(b).Count;
    }

    public static bool Edges(int x)
    {
        Spec.Ensures<bool>(r => r, "The empty set is a subset of every set, a proper one of a non-empty set, and overlaps none.");
        var e = ImmutableHashSet<int>.Empty;
        var s = e.Add(x);
        return e.IsSubsetOf(s) && e.IsProperSubsetOf(s) && !e.IsProperSubsetOf(e) && !e.Overlaps(s) && s.IsSupersetOf(e) && s.SetEquals(s.Union(e));
    }

    public static bool Members(int x, int y)
    {
        Spec.Ensures<bool>(r => r == (x != y), "SymmetricExcept keeps what is in one only.");
        return ImmutableHashSet<int>.Empty.Add(x).SymmetricExcept(ImmutableHashSet<int>.Empty.Add(y)).Contains(x);
    }
}
