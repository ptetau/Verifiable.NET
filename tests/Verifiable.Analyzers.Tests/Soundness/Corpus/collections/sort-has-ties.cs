// Two items may have the same key, so the order is not strict.
// @expect: rejected
// @witness: Corpus.Collections.SortTies.Run()
using System;
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SortTies
{
    public static ImmutableList<long> Run()
    {
        ImmutableList<long> values = [1, 1];
        Spec.Ensures<ImmutableList<long>>(r => r[0] < r[1], "Forgets ties.");
        return values.Order().ToImmutableList();
    }
}
