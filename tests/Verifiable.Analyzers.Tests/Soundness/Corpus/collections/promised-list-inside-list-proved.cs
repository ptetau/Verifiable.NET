// Promised (decision 0018): a rule about a list inside a list.
// @expect: proved
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public sealed record InnerLine(long Net);

[Verifiable]
public sealed record InnerInvoice(int Number, ImmutableList<InnerLine> Lines);

[Verifiable]
public static class PromisedListInsideList
{
    public static bool NoneNegative(ImmutableList<InnerInvoice> invoices)
    {
        Spec.Ensures<bool>(
            r => r == Spec.ForAll(0, invoices.Count, i => Spec.ForAll(0, invoices[i].Lines.Count, j => invoices[i].Lines[j].Net >= 0)),
            "Every line of every invoice.");
        return invoices.All(v => v.Lines.All(l => l.Net >= 0));
    }

    public static bool AnyZero(ImmutableArray<InnerInvoice> invoices)
    {
        Spec.Requires(!invoices.IsDefault, "An initialized array.");
        Spec.Ensures<bool>(
            r => r == Spec.Exists(0, invoices.Length, i => Spec.Exists(0, invoices[i].Lines.Count, j => invoices[i].Lines[j].Net == 0)),
            "Some line of some invoice.");
        return invoices.Any(v => v.Lines.Any(l => l.Net == 0));
    }

    public static bool AnySeven(ImmutableList<ImmutableList<int>> rows)
    {
        Spec.Ensures<bool>(r => r == Spec.Exists(0, rows.Count, i => Spec.Exists(0, rows[i].Count, j => rows[i][j] == 7)), "A seven in some row.");
        return rows.Any(row => row.Any(x => x == 7));
    }
}
