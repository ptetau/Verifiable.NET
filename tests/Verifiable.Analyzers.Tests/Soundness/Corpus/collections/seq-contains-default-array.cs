// A default ImmutableArray throws NullReferenceException on Contains, IndexOf and Remove.
// @expect: rejected
// @witness: Corpus.Collections.SeqContainsDefaultArray.Has(1)
// @witness: Corpus.Collections.SeqContainsDefaultArray.Find(1)
// @witness: Corpus.Collections.SeqContainsDefaultArray.Drop(1)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SeqContainsDefaultArray
{
    public static bool Has(int x)
    {
        Spec.Ensures<bool>(r => !r, "Nothing in it.");
        var a = default(ImmutableArray<int>);
        return a.Contains(x);
    }

    public static int Find(int x)
    {
        Spec.Ensures<int>(r => r == -1, "Nothing in it.");
        var a = default(ImmutableArray<int>);
        return a.IndexOf(x);
    }

    public static int Drop(int x)
    {
        Spec.Ensures<int>(r => r == 0, "Nothing in it.");
        var a = default(ImmutableArray<int>);
        return a.Remove(x).Length;
    }
}
