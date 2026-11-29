// ImmutableList == compares references: two lists built separately with the same items are not ==.
// @expect: rejected
// @witness: Corpus.Types.ImmutableListReference.Same(1)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class ImmutableListReference
{
    public static bool Same(int x)
    {
        Spec.Ensures<bool>(r => r == true, "Lists with equal items are equal.");
        var a = ImmutableList<int>.Empty.Add(x);
        var b = ImmutableList<int>.Empty.Add(x);
        return a == b;
    }
}
