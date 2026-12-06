// #267: Clear returns an empty set as it is. A hash set whose last item was removed is empty but is not Empty, so the record
// holding its Clear() is not equal to one holding Empty (a record compares a set by reference).
// @expect: rejected
// @witness: Corpus.Collections.ComparerClearSet.Same()
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public sealed record ComparerClearHolder(ImmutableHashSet<int> Set);

[Verifiable]
public static class ComparerClearSet
{
    public static bool Same()
    {
        Spec.Ensures<bool>(r => r, "Wrong: the emptied set is not the Empty object.");
        var s = ImmutableHashSet<int>.Empty.Add(1).Remove(1);
        return new ComparerClearHolder(s.Clear()) == new ComparerClearHolder(ImmutableHashSet<int>.Empty);
    }
}
