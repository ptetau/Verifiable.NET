// ImmutableHashSet == compares references: two sets built separately with the same items are not ==.
// @expect: rejected
// @witness: Corpus.Types.ImmutableSetReference.Same(3)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class ImmutableSetReference
{
    public static bool Same(int x)
    {
        Spec.Ensures<bool>(r => r == true, "Sets with equal items are equal.");
        var a = ImmutableHashSet<int>.Empty.Add(x);
        var b = ImmutableHashSet<int>.Empty.Add(x);
        return a == b;
    }
}
