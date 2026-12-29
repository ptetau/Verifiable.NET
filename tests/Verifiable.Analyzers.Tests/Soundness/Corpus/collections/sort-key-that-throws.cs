// The key is read of every item, so it must not throw for any.
// @expect: rejected
// @witness: Corpus.Collections.SortKeyThrows.Run()
using System;
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SortKeyThrows
{
    public static ImmutableList<int> Run() => Sorted([1, 0]);

    public static ImmutableList<int> Sorted(ImmutableList<int> values) => values.OrderBy(v => 10 / v).ToImmutableList();
}
