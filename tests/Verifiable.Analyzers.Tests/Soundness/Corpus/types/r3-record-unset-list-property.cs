// new R3Bag(1) does not set Items, so it is null and Items.Count throws; it is not an empty list.
// @expect: rejected
// @witness: Corpus.Types.R3UnsetItems.CountOf(1)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed record R3Bag(int N)
{
    public ImmutableList<int> Items { get; init; }
}

[Verifiable]
public static class R3UnsetItems
{
    public static int CountOf(int n)
    {
        Spec.Ensures<int>(r => r == 0, "No items yet.");
        return new R3Bag(n).Items.Count;
    }
}
