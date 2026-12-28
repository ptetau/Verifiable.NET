// With no invariant, what a local held before the loop is not known after it: seen is no longer 0 when there is an item.
// @expect: rejected
// @witness: Corpus.Control.ForeachForgetsStart.Run(System.Collections.Immutable.ImmutableList.Create(5))
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Control;

[Verifiable]
public static class ForeachForgetsStart
{
    public static int Run(ImmutableList<int> xs)
    {
        Spec.Ensures<int>(r => r == 0, "Nothing is seen.");
        var seen = 0;
        foreach (var x in xs)
        {
            seen = x;
        }
        return seen;
    }
}
