// ImmutableDictionary.Equals compares references: two dictionaries built separately with the same entries are not equal.
// @expect: rejected
// @witness: Corpus.Types.ImmutableDictReference.Same(1, 2)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class ImmutableDictReference
{
    public static bool Same(int k, int v)
    {
        Spec.Ensures<bool>(r => r == true, "Dictionaries with equal entries are equal.");
        var a = ImmutableDictionary<int, int>.Empty.SetItem(k, v);
        var b = ImmutableDictionary<int, int>.Empty.SetItem(k, v);
        return a.Equals(b);
    }
}
