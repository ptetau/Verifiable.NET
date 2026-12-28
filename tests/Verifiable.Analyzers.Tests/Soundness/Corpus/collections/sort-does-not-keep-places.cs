// A sort moves items, so the first item is not the one that was first.
// @expect: rejected
// @witness: Corpus.Collections.SortMoves.Run()
using System;
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SortMoves
{
    public static long Run()
    {
        ImmutableList<long> values = [2, 1];
        Spec.Ensures<long>(r => r == 2, "Forgets the sort.");
        return values.Order().First();
    }
}
