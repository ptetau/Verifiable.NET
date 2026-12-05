// Sortedness of neighbours gives sortedness of any two places: a lemma by induction on the distance between them.
// @expect: proved
using System.Collections.Immutable;
using System.Diagnostics;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class GhostLemmaSorted
{
    [Ghost, Conditional("VERIFIABLE_SPEC")]
    public static void Apart(ImmutableArray<int> xs, int i, int j)
    {
        Spec.Requires(!xs.IsDefault && 0 <= i && i <= j && j < xs.Length &&
            Spec.ForAll(0, xs.Length - 1, k => xs[k] <= xs[k + 1]), "Sorted, i before j.");
        Spec.Decreases(j - i, "j comes closer to i.");
        Spec.Ensures(xs[i] <= xs[j], "Earlier is not larger.");
        if (i < j) Apart(xs, i, j - 1);
    }

    public static int Spread(ImmutableArray<int> xs)
    {
        Spec.Requires(!xs.IsDefault && xs.Length > 0 && xs.Length <= 1000 &&
            Spec.ForAll(0, xs.Length - 1, k => xs[k] <= xs[k + 1]) && xs[0] >= 0 && xs[xs.Length - 1] <= 1000, "Sorted, small.");
        Spec.Ensures<int>(r => r >= 0, "The last is the largest.");
        Apart(xs, 0, xs.Length - 1);
        return xs[xs.Length - 1] - xs[0];
    }
}
