// Two lemmas: a bound on a sum (by induction) and the split of a range in two (the built-in split law). Together they
// show the total of two halves is the whole total, with no overflow in the long addition.
// @expect: proved
using System.Collections.Immutable;
using System.Diagnostics;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class GhostLemmaSumSplit
{
    [Ghost, Conditional("VERIFIABLE_SPEC")]
    public static void Bounded(ImmutableArray<int> xs, int s, int e)
    {
        Spec.Requires(!xs.IsDefault && 0 <= s && s <= e && e <= xs.Length && xs.All(x => x >= 0 && x <= 100), "Small items.");
        Spec.Decreases(e - s, "The range gets shorter.");
        Spec.Ensures(Spec.Sum(s, e, i => (long)xs[i]) >= 0 && Spec.Sum(s, e, i => (long)xs[i]) <= 100L * (e - s), "At most 100 a term.");
        if (s < e) Bounded(xs, s, e - 1);
    }

    [Ghost, Conditional("VERIFIABLE_SPEC")]
    public static void SplitAt(ImmutableArray<int> xs, int k)
    {
        Spec.Requires(!xs.IsDefault && 0 <= k && k <= xs.Length && xs.All(x => x >= 0 && x <= 100), "k inside.");
        Spec.Ensures(Spec.Sum(0, xs.Length, i => (long)xs[i]) == Spec.Sum(0, k, i => (long)xs[i]) + Spec.Sum(k, xs.Length, i => (long)xs[i]),
            "The whole is the two halves.");
        Bounded(xs, 0, k);
        Bounded(xs, k, xs.Length);
    }

    public static long Halves(ImmutableArray<int> xs, int k)
    {
        Spec.Requires(!xs.IsDefault && 0 <= k && k <= xs.Length && xs.All(x => x >= 0 && x <= 100), "k inside.");
        Spec.Ensures<long>(r => r == Spec.Sum(0, xs.Length, i => (long)xs[i]), "The total.");
        SplitAt(xs, k);
        long left = 0;
        for (var i = 0; i < k; i++)
        {
            Spec.LoopInvariant(0 <= i && i <= k && left >= 0 && left <= 100L * i && left == Spec.Sum(0, i, j => (long)xs[j]), "Left part.");
            Spec.Decreases(k - i, "i goes up.");
            left += xs[i];
        }
        long right = 0;
        for (var i = k; i < xs.Length; i++)
        {
            Spec.LoopInvariant(k <= i && i <= xs.Length && right >= 0 && right <= 100L * (i - k) && right == Spec.Sum(k, i, j => (long)xs[j]), "Right part.");
            Spec.Decreases(xs.Length - i, "i goes up.");
            right += xs[i];
        }
        return left + right;
    }
}
