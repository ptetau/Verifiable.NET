// A set made with a case-insensitive comparer holds "a" and "A" as one item.
// @expect: rejected
// @witness: Corpus.Types.R3SetComparer.TwoItems()
using System;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class R3SetComparer
{
    public static int TwoItems()
    {
        Spec.Ensures<int>(r => r == 2, "Two different strings are two items.");
        var s = ImmutableHashSet.Create<string>(StringComparer.OrdinalIgnoreCase).Add("a").Add("A");
        return s.Count;
    }
}
