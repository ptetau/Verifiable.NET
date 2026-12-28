// A filter that keeps a line on the limit does not keep only lines above it (decision 0018's second rule).
// @expect: rejected
// @witness: Corpus.Collections.PromisedFilterWrongCondition.Run()
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class PromisedFilterWrongCondition
{
    public static ImmutableList<int> Above(ImmutableList<int> amounts, int limit)
    {
        Spec.Ensures<ImmutableList<int>>(r => Spec.ForAll(0, r.Count, k => r[k] > limit), "Only what is above the limit.");
        return amounts.Where(a => a >= limit).ToImmutableList();
    }

    public static ImmutableList<int> Run() => Above([5], 5);
}
