// The split law is false for a decimal sum that rounds: Sum(0, 3) of [1e28, 0.5, 0.5] is 1e28 (each 0.5 is rounded
// away, ties to even), but Sum(0, 1) + Sum(1, 3) is 1e28 + 1. Checked on .NET 8 to 11.
// @expect: rejected
// @witness: Corpus.Calls.SumSplitDecimalRounds.Split(System.Collections.Immutable.ImmutableArray.Create(10000000000000000000000000000m, 0.5m, 0.5m), 1)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class SumSplitDecimalRounds
{
    public static decimal Split(ImmutableArray<decimal> xs, int k)
    {
        Spec.Requires(!xs.IsDefault && 0 <= k && k <= xs.Length, "k inside.");
        Spec.Ensures<decimal>(r => r == Spec.Sum(0, xs.Length, i => xs[i]), "Wrong: decimal + is not associative.");
        return Spec.Sum(0, k, i => xs[i]) + Spec.Sum(k, xs.Length, i => xs[i]);
    }
}
