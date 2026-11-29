// A dictionary made with a case-insensitive comparer treats "a" and "A" as one key.
// @expect: rejected
// @witness: Corpus.Types.R3DictComparer.TwoKeys()
using System;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class R3DictComparer
{
    public static int TwoKeys()
    {
        Spec.Ensures<int>(r => r == 2, "Two different strings are two keys.");
        var d = ImmutableDictionary.Create<string, int>(StringComparer.OrdinalIgnoreCase).SetItem("a", 1).SetItem("A", 2);
        return d.Count;
    }
}
