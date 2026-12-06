// #267: SetItem keeps the old value when the default value comparer finds it equal to the new one. double.Equals finds -0.0
// equal to 0.0, so the dictionary keeps 0.0 and 1 / d[1] is +Infinity.
// @expect: rejected
// @witness: Corpus.Collections.ComparerNegativeZero.Reciprocal()
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class ComparerNegativeZero
{
    public static double Reciprocal()
    {
        Spec.Ensures<double>(r => r < 0, "Wrong: the old 0.0 stays.");
        var d = ImmutableDictionary<int, double>.Empty.SetItem(1, 0.0).SetItem(1, -0.0);
        return 1.0 / d[1];
    }
}
