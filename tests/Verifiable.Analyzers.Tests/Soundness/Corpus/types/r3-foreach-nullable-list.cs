// xs may be null, and foreach over a null list throws NullReferenceException.
// @expect: rejected
// @witness: Corpus.Types.R3ForeachNull.Sum(null)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class R3ForeachNull
{
    public static int Sum(ImmutableList<int>? xs)
    {
        Spec.Ensures<int>(r => r >= 0, "Counts the items.");
        var n = 0;
        foreach (var x in xs!)
        {
            Spec.LoopInvariant(n >= 0 && n < 1000000, "Counted so far.");
            if (n < 999999) n++;
        }
        return n;
    }
}
