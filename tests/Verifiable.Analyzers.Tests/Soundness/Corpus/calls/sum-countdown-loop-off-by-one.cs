// A loop that adds from the end, with an invariant one place off: after the first pass total holds xs[n - 1], but
// Sum(j + 1, n) is then empty.
// @expect: rejected
// @witness: Corpus.Calls.SumCountdownOffByOne.Total(System.Collections.Immutable.ImmutableArray.Create(5, 7))
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class SumCountdownOffByOne
{
    public static long Total(ImmutableArray<int> xs)
    {
        Spec.Requires(!xs.IsDefault && xs.Length <= 1000 && xs.All(x => x >= -1000 && x <= 1000), "Small items.");
        long total = 0;
        var j = xs.Length;
        while (j > 0)
        {
            Spec.LoopInvariant(0 <= j && j <= xs.Length && total >= -1000L * (xs.Length - j) && total <= 1000L * (xs.Length - j) &&
                total == Spec.Sum(j + 1, xs.Length, i => (long)xs[i]), "Wrong: one place off.");
            Spec.Decreases(j, "j goes down.");
            j--;
            total += xs[j];
        }
        return total;
    }
}
