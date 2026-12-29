// A chosen term is as large as its larger arm, so the sum of two of them does not fit a decimal.
// @expect: rejected
// @witness: Corpus.Collections.SumOfChoiceOverflows.Run()
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SumOfChoiceOverflows
{
    public static decimal Total(ImmutableList<int> xs) => Spec.Sum(0, xs.Count, k => xs[k] > 0 ? 79228162514264337593543950335m : 0m);

    public static decimal Run() => Total([1, 1]);
}
