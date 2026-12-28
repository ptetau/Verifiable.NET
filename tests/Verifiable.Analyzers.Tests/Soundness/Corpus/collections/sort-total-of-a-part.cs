// The first items of a sorted list are not the first items of the list it came from, so neither are their totals.
// @expect: rejected
// @witness: Corpus.Collections.SortPartTotal.Run([2, 1])
using System;
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SortPartTotal
{
    public static ImmutableList<int> Run(ImmutableList<int> values)
    {
        Spec.Requires(values.Count == 2, "Two.");
        Spec.Ensures<ImmutableList<int>>(r => Spec.Sum(0, 1, k => (long)r[k]) == Spec.Sum(0, 1, k => (long)values[k]), "Forgets the sort.");
        return values.OrderBy(v => v).ToImmutableList();
    }
}
