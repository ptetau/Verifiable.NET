// A promised rule (decision 0018): every item kept by a filter meets its condition.
// @expect: proved
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public sealed record FkLine(decimal Net, bool Paid);

[Verifiable]
public static class PromisedFilterKeepsCondition
{
    public static ImmutableList<FkLine> Unpaid(ImmutableList<FkLine> lines)
    {
        Spec.Ensures<ImmutableList<FkLine>>(r => Spec.ForAll(0, r.Count, k => !r[k].Paid), "Only what is unpaid.");
        return lines.Where(l => !l.Paid).ToImmutableList();
    }

    public static ImmutableList<FkLine> LargeUnpaid(ImmutableList<FkLine> lines, decimal least)
    {
        Spec.Ensures<ImmutableList<FkLine>>(r => Spec.ForAll(0, r.Count, k => !r[k].Paid && r[k].Net >= least), "Only what is unpaid and large.");
        return lines.Where(l => !l.Paid && l.Net >= least).ToImmutableList();
    }
}
