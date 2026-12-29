// A total that leaves the first line out is not the sum of the lines (decision 0018's first rule).
// @expect: rejected
// @witness: Corpus.Collections.PromisedTotalSkipsOne.Run()
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public sealed record TsLine(decimal Net);

[Verifiable]
public static class PromisedTotalSkipsOne
{
    public static decimal Total(ImmutableList<TsLine> lines)
    {
        Spec.Ensures<decimal>(r => r == Spec.Sum(0, lines.Count, k => lines[k].Net), "The total is the sum of the lines.");
        var total = 0m;
        for (var i = 1; i < lines.Count; i++)
        {
            Spec.LoopInvariant(i >= 1, "In range.");
            Spec.Decreases(lines.Count - i);
            total += lines[i].Net;
        }

        return total;
    }

    public static decimal Run() => Total([new TsLine(1m), new TsLine(2m)]);
}
