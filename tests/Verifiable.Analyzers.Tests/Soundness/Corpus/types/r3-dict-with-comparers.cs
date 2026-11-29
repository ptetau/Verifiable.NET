// WithComparers gives the dictionary a case-insensitive key comparer, so "a" and "A" are one key.
// @expect: rejected
// @witness: Corpus.Types.R3DictWithComparers.TwoKeys()
using System;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class R3DictWithComparers
{
    public static int TwoKeys()
    {
        Spec.Ensures<int>(r => r == 2, "Two different strings are two keys.");
        var d = ImmutableDictionary<string, int>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase).SetItem("a", 1).SetItem("A", 2);
        return d.Count;
    }
}
