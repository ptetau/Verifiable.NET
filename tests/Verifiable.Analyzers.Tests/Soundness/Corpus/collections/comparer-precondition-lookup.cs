// #267: a lookup in a precondition runs the set's comparer too. One that answers differently each time makes both
// preconditions hold, so the model's "they contradict each other" proves anything.
// @expect: rejected
// @witness: Corpus.Collections.ComparerPrecondition.Both(Corpus.Collections.ComparerPreconditionMake.Flipping())
using System.Collections.Generic;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

public sealed class ComparerFlipping : IEqualityComparer<int>
{
    private bool _next = true;

    public bool Equals(int a, int b)
    {
        var answer = _next;
        _next = !_next;
        return answer;
    }

    public int GetHashCode(int a) => 0;
}

[Unverifiable]
public static class ComparerPreconditionMake
{
    public static ImmutableHashSet<int> Flipping() => ImmutableHashSet.Create<int>(new ComparerFlipping()).Add(5);
}

[Verifiable]
public static class ComparerPrecondition
{
    public static int Both(ImmutableHashSet<int> s)
    {
        Spec.Requires(s.Contains(3), "3 is there.");
        Spec.Requires(!s.Contains(3), "3 is not there.");
        Spec.Ensures<int>(r => r == 1, "Wrong: the two preconditions hold together under this comparer.");
        return 2;
    }
}
