// An ImmutableList seen through IReadOnlyList is still that list, so its count is known.
// @expect: proved
// @open-types: set aside
using System.Collections.Generic;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class R3KnownList
{
    public static int CountOne(int x)
    {
        Spec.Ensures<int>(r => r == 1, "One item.");
        IReadOnlyList<int> xs = ImmutableList.Create(x);
        return xs.Count;
    }
}
