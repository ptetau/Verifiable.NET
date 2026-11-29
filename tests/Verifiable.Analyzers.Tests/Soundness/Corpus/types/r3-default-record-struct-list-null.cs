// new R3ItemsBox() of a record struct runs no constructor, so its ImmutableList member is null and Count throws.
// @expect: rejected
// @witness: Corpus.Types.R3DefaultBox.CountOfNew()
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

public readonly record struct R3ItemsBox(ImmutableList<int> Items, int Tag);

[Verifiable]
public static class R3DefaultBox
{
    public static int CountOfNew()
    {
        Spec.Ensures<int>(r => r >= 0, "A count is never negative.");
        var b = new R3ItemsBox();
        return b.Items.Count;
    }
}
