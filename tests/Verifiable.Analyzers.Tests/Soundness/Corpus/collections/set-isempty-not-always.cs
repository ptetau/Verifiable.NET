// Remove of a member that is not there leaves the set as it was: it is not always empty after one Remove.
// @expect: rejected
// @witness: Corpus.Collections.SetIsEmptyNotAlways.Gone(1, 2)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SetIsEmptyNotAlways
{
    public static bool Gone(int x, int y)
    {
        Spec.Ensures<bool>(r => r, "Wrong: one Remove empties a set of one.");
        return ImmutableHashSet<int>.Empty.Add(x).Remove(y).IsEmpty;
    }
}
