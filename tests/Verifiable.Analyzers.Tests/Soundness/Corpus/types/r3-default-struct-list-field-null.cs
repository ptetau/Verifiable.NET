// A default struct holds null in its ImmutableList field, so reading Items.Count throws; the list is not empty.
// @expect: rejected
// @witness: Corpus.Types.R3DefaultHolder.CountOfDefault()
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

public struct R3ListHolder
{
    public ImmutableList<int> Items;
}

[Verifiable]
public static class R3DefaultHolder
{
    public static int CountOfDefault()
    {
        Spec.Ensures<int>(r => r == 0, "A default holder has no items.");
        var h = default(R3ListHolder);
        return h.Items.Count;
    }
}
