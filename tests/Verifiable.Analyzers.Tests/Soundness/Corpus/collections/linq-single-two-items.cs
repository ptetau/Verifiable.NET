// Single throws InvalidOperationException for a sequence of two items, and SingleOrDefault too (it returns default only for none).
// @expect: rejected
// @witness: Corpus.Collections.LinqSingleTwoItems.One(1, 2)
// @witness: Corpus.Collections.LinqSingleTwoItems.OneOrNone(1, 2)
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class LinqSingleTwoItems
{
    public static int One(int a, int b)
    {
        Spec.Ensures<int>(r => r == a || r == b, "Wrong: one of the two.");
        return ImmutableList.Create(a, b).Single();
    }

    public static int OneOrNone(int a, int b)
    {
        Spec.Ensures<int>(r => r == a || r == b || r == 0, "Wrong: one of the two, or 0.");
        return ImmutableArray.Create(a, b).SingleOrDefault();
    }
}
