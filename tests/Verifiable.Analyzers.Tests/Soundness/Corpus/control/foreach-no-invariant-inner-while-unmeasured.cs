// A foreach needs no annotation, but a while loop inside it still needs a measure: this one never ends.
// @expect: rejected
// @no-witness: a run of it never returns.
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Control;

[Verifiable]
public static class ForeachAroundEndlessWhile
{
    public static int Run(ImmutableList<int> xs)
    {
        Spec.Ensures<int>(r => r == 0, "Never reached when there is an item.");
        var n = 0;
        foreach (var x in xs)
        {
            while (x == x)
            {
                n = 1;
            }
        }
        return 0;
    }
}
