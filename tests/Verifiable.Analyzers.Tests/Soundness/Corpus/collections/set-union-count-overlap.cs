// Two sets may share members: the count of their union is not the sum of their counts.
// @expect: rejected
// @witness: Corpus.Collections.SetUnionCountOverlap.Size(1, 1)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SetUnionCountOverlap
{
    public static int Size(int x, int y)
    {
        Spec.Ensures<int>(r => r == 2, "Wrong: one member each.");
        return ImmutableHashSet<int>.Empty.Add(x).Union(ImmutableHashSet<int>.Empty.Add(y)).Count;
    }
}
