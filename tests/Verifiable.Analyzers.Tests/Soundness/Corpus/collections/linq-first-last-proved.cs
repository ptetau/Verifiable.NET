// A correct program: First, Last, Single and ElementAt of a sequence with enough items, the OrDefault forms on an empty one.
// @expect: proved
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class LinqFirstLastProved
{
    public static int Ends(int a, int b)
    {
        Spec.Requires(a > -1000 && a < 1000 && b > -1000 && b < 1000, "Small.");
        Spec.Ensures<int>(r => r == a * 10 + b, "First and Last.");
        var xs = ImmutableList.Create(a, b);
        return xs.First() * 10 + xs.Last();
    }

    public static int Defaults(int a)
    {
        Spec.Ensures<int>(r => r == 0, "Every OrDefault form of an empty list is 0.");
        var xs = ImmutableList<int>.Empty;
        return xs.FirstOrDefault() + xs.LastOrDefault() + xs.SingleOrDefault() + xs.ElementAtOrDefault(a);
    }

    public static int Only(int a)
    {
        Spec.Ensures<int>(r => r == a, "The only item above 100.");
        Spec.Requires(a > 100, "Above the others.");
        return ImmutableArray.Create(1, a, 2).Single(x => x > 100);
    }

    public static int FirstMatch(int a)
    {
        Spec.Ensures<int>(r => r == 2, "The first item above 1 is at 1.");
        Spec.Requires(a > 1, "Above 1 too.");
        return ImmutableList.Create(0, 2, a).First(x => x > 1);
    }
}
