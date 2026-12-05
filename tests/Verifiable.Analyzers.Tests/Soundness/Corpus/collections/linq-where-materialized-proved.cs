// A correct program: a filtered query made into a list holds only items that pass the filter, all of them.
// @expect: proved
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class LinqWhereMaterializedProved
{
    public static int Positives(int a, int b)
    {
        Spec.Ensures<int>(r => r == (a > 0 ? 1 : 0) + (b > 0 ? 1 : 0), "One for each positive item.");
        var kept = ImmutableList.Create(a, b).Where(x => x > 0).ToImmutableList();
        return kept.All(x => x > 0) ? kept.Count : -1;
    }

    public static int Mapped(int a)
    {
        Spec.Requires(a > -1000 && a < 1000, "Small.");
        Spec.Ensures<int>(r => r == a + 1, "Mapped in order.");
        return ImmutableArray.Create(a, 7).Select(x => x + 1).ToImmutableArray()[0];
    }
}
