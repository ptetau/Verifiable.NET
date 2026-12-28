// A foreach needs no loop invariant (decision 0017): it ends on its own, and what the postconditions ask holds without one.
// @expect: proved
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Control;

[Verifiable]
public static class ForeachWithoutInvariant
{
    public static int FirstLarge(ImmutableList<int> xs, int limit)
    {
        Spec.Ensures<int>(r => r == limit || r > limit, "An item over the limit, or the limit.");
        foreach (var x in xs)
        {
            if (x > limit) return x;
        }
        return limit;
    }

    public static bool AnyNegative(ImmutableArray<int> xs)
    {
        Spec.Requires(!xs.IsDefault, "An initialized array.");
        var found = false;
        foreach (var x in xs)
        {
            if (x < 0) found = true;
        }
        return found;
    }

    public static int UsesItemFacts(ImmutableList<int> xs)
    {
        Spec.Requires(xs.All(x => x >= 1 && x <= 100), "Small items.");
        Spec.Ensures<int>(r => r == 7, "Dividing by an item never fails.");
        foreach (var x in xs)
        {
            _ = 100 / x;
        }
        return 7;
    }
}
