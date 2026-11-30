// Under [CheckedArithmetic] LINQ Count is an int: of {x, 1, -1}, one or two items are positive.
// @expect: proved
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
[CheckedArithmetic]
public static class R3CheckedLinqCount
{
    public static int Positives(int x)
    {
        Spec.Ensures<int>(r => r == (x > 0 ? 2 : 1), "1 is positive, -1 is not, x when it is above 0.");
        return ImmutableArray.Create(x, 1, -1).Count(v => v > 0);
    }

    public static int AtMost(ImmutableList<int> xs, int y)
    {
        Spec.Ensures<int>(r => r >= 0 && r <= xs.Count, "No more than every item.");
        return xs.Count(v => v > y);
    }
}
