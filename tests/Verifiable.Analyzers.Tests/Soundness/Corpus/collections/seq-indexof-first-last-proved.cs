// A correct program: IndexOf finds the first equal item, LastIndexOf the last, and both give -1 when there is none.
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SeqIndexOfFirstLast
{
    public static int First(int x)
    {
        Spec.Ensures<int>(r => r == (x == 1 ? 0 : x == 2 ? 1 : -1), "The first 1 is at 0, the first 2 at 1.");
        return ImmutableArray.Create(1, 2, 1, 2).IndexOf(x);
    }

    public static int Last(int x)
    {
        Spec.Ensures<int>(r => r == (x == 1 ? 2 : x == 2 ? 3 : -1), "The last 1 is at 2, the last 2 at 3.");
        return ImmutableList.Create(1, 2, 1, 2).LastIndexOf(x);
    }

    public static int InEmpty(int x)
    {
        Spec.Ensures<int>(r => r == -1, "Nothing is found in an empty list.");
        return ImmutableList<int>.Empty.IndexOf(x);
    }

    public static bool Has(int x, int y)
    {
        Spec.Ensures<bool>(r => r == (x == y || x == y + 1), "Contains compares every item.");
        Spec.Requires(y > -100 && y < 100, "Small.");
        return ImmutableList.Create(y, y + 1).Contains(x);
    }
}
