// The new list says its items are not null, and Read relies on that, but the source may hold a null.
// @expect: rejected
// @witness: Corpus.Collections.SpreadNullableItems.First(System.Collections.Immutable.ImmutableList.Create<Corpus.Collections.SpreadItem?>(new Corpus.Collections.SpreadItem?[] { null }))
#nullable enable
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public sealed record SpreadItem(int Value);

[Verifiable]
public static class SpreadNullableItems
{
    private static int Read(ImmutableList<SpreadItem> xs)
    {
        Spec.Requires(xs.Count > 0, "Not empty.");
        return xs[0].Value;
    }

    public static int First(ImmutableList<SpreadItem?> xs)
    {
        Spec.Requires(xs.Count > 0, "Not empty.");
#pragma warning disable CS8601, CS8604, CS8620
        ImmutableList<SpreadItem> ys = [.. xs];
#pragma warning restore CS8601, CS8604, CS8620
        return Read(ys);
    }
}
