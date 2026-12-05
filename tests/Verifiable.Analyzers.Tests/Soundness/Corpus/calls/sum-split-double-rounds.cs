// The split law is false for a double sum: Sum(0, 3) of [1e16, 1, 1] is 1e16 (each 1 is rounded away, ties to even),
// but Sum(0, 1) + Sum(1, 3) is 1e16 + 2. Checked on .NET 8 to 11.
// @expect: rejected
// @witness: Corpus.Calls.SumSplitDoubleRounds.Split(System.Collections.Immutable.ImmutableArray.Create(1e16, 1.0, 1.0), 1)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class SumSplitDoubleRounds
{
    public static double Split(ImmutableArray<double> xs, int k)
    {
        Spec.Requires(!xs.IsDefault && 0 <= k && k <= xs.Length, "k inside.");
        Spec.Ensures<double>(r => r == Spec.Sum(0, xs.Length, i => xs[i]), "Wrong: double + is not associative.");
        return Spec.Sum(0, k, i => xs[i]) + Spec.Sum(k, xs.Length, i => xs[i]);
    }
}
