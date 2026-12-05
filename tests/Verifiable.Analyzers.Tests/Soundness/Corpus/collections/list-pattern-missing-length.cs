// A switch over list patterns that misses a length throws SwitchExpressionException for it: two items match neither arm.
// @expect: rejected
// @witness: Corpus.Collections.ListPatternMissingLength.Sum(1, 2)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class ListPatternMissingLength
{
    public static int Sum(int a, int n)
    {
        Spec.Requires(n >= 0 && n <= 3, "Up to three items.");
#pragma warning disable CS8509
        var xs = n == 0 ? ImmutableArray<int>.Empty : n == 1 ? ImmutableArray.Create(a) : n == 2 ? ImmutableArray.Create(a, a) : ImmutableArray.Create(a, a, a);
        return xs switch
        {
            [] => 0,
            [var x] => x,
            [_, _, _] => 3,
        };
#pragma warning restore CS8509
    }
}
