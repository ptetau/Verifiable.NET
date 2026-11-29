// `n ?? xs.Count(x => (int)x > 0)`: the explicit cast inside a lambda inside `??` throws for a null element.
// @expect: rejected
// @witness: Corpus.Controls.CoalesceLambdaCast.Run()
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Controls;

[Verifiable]
public static class CoalesceLambdaCast
{
    public static int Count(int? n, ImmutableList<int?> xs)
    {
        Spec.Ensures<int>(r => r >= 0 || r < 0, "Returns an int without throwing.");
        return n ?? xs.Count(x => (int)x > 0);
    }

    public static int Run()
    {
        Spec.Ensures<int>(r => r >= 0 || r < 0, "Returns an int without throwing.");
        return Count(null, ImmutableList.Create<int?>(1, null));
    }
}
