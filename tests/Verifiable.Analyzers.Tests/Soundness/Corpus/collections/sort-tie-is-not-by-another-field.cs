// With one key, items that tie keep the order they had.
// @expect: rejected
// @witness: Corpus.Collections.SortTie.Run()
using System;
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

public sealed record TiedLine(int Day, long Units);

[Verifiable]
public static class SortTie
{
    public static ImmutableList<TiedLine> Run()
    {
        ImmutableList<TiedLine> lines = [new(1, 2), new(1, 1)];
        Spec.Ensures<ImmutableList<TiedLine>>(r => r[0].Units <= r[1].Units, "Forgets ThenBy.");
        return lines.OrderBy(l => l.Day).ToImmutableList();
    }
}
