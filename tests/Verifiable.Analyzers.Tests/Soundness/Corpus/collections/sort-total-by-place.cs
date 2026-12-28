// A sum whose terms depend on the place of each item changes when the items move.
// @expect: rejected
// @witness: Corpus.Collections.SortPlaceTotal.Run([2, 1])
using System;
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SortPlaceTotal
{
    public static ImmutableList<int> Run(ImmutableList<int> values)
    {
        Spec.Requires(values.Count == 2, "Two.");
        Spec.Ensures<ImmutableList<int>>(r => Spec.Sum(0, 2, k => (long)k * r[k]) == Spec.Sum(0, 2, k => (long)k * values[k]), "Forgets the sort.");
        return values.OrderBy(v => v).ToImmutableList();
    }
}
