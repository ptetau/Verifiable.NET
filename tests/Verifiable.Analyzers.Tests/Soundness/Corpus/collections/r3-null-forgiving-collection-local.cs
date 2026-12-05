// The null-forgiving operator does not make a nullable local non-null: l!.Count throws NullReferenceException when l is null.
// @expect: rejected
// @witness: Corpus.Collections.NullForgivingCollectionLocal.Size(true)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class NullForgivingCollectionLocal
{
    public static int Size(bool none)
    {
        Spec.Ensures<int>(r => r == 0, "An empty list.");
        ImmutableList<int>? l = none ? null : ImmutableList<int>.Empty;
        return l!.Count;
    }
}
