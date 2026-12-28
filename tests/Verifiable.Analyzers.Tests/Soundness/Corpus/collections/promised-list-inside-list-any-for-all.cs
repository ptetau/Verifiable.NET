// One good line in each invoice is not every line of it.
// @expect: rejected
// @witness: Corpus.Collections.AnyLineForAll.Run()
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public sealed record AnyLine(long Net);

[Verifiable]
public sealed record AnyInvoice(int Number, ImmutableList<AnyLine> Lines);

[Verifiable]
public static class AnyLineForAll
{
    public static bool NoneNegative(ImmutableList<AnyInvoice> invoices)
    {
        Spec.Ensures<bool>(
            r => r == Spec.ForAll(0, invoices.Count, i => Spec.ForAll(0, invoices[i].Lines.Count, j => invoices[i].Lines[j].Net >= 0)),
            "Every line of every invoice.");
        return invoices.All(v => v.Lines.Any(l => l.Net >= 0));
    }

    public static bool Run() => NoneNegative([new AnyInvoice(1, [new AnyLine(1), new AnyLine(-1)])]);
}
