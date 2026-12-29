// NaN has no place in the order of <, so a floating-point key is refused.
// @expect: rejected
// @witness: Corpus.Collections.SortByDouble.Run()
using System;
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SortByDouble
{
    public static ImmutableList<double> Run()
    {
        ImmutableList<double> values = [1.0, double.NaN];
        Spec.Ensures<ImmutableList<double>>(r => r[0] <= r[1], "In order.");
        return values.Order().ToImmutableList();
    }
}
