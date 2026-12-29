// Promised (decision 0018): an entry built from known lines adds up to zero.
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public sealed record BalancedEntry(int Account, long Units);

[Verifiable]
public static class PromisedEntryBalances
{
    public static ImmutableList<BalancedEntry> Literal(int from, int to, long amount)
    {
        Spec.Requires(amount > 0 && amount < 1_000_000, "A sensible amount.");
        Spec.Ensures<ImmutableList<BalancedEntry>>(r => Spec.Sum(0, r.Count, k => (decimal)r[k].Units) == 0m, "It balances.");
        return [new BalancedEntry(to, amount), new BalancedEntry(from, -amount)];
    }

    public static ImmutableList<BalancedEntry> Added(int from, int to, long amount)
    {
        Spec.Requires(amount > 0 && amount < 1_000_000, "A sensible amount.");
        Spec.Ensures<ImmutableList<BalancedEntry>>(r => Spec.Sum(0, r.Count, k => r[k].Units) == 0, "It balances.");
        return ImmutableList<BalancedEntry>.Empty.Add(new BalancedEntry(to, amount)).Add(new BalancedEntry(from, -amount));
    }

    public static ImmutableList<BalancedEntry> WithTax(int bank, int sales, int tax, long net, long vat)
    {
        Spec.Requires(net > 0 && net < 1_000_000 && vat >= 0 && vat < 1_000_000, "Sensible amounts.");
        Spec.Ensures<ImmutableList<BalancedEntry>>(r => Spec.Sum(0, r.Count, k => (decimal)r[k].Units) == 0m, "It balances.");
        if (vat == 0)
        {
            return [new BalancedEntry(bank, net), new BalancedEntry(sales, -net)];
        }
        return [new BalancedEntry(bank, net + vat), new BalancedEntry(sales, -net), new BalancedEntry(tax, -vat)];
    }

    public static ImmutableList<BalancedEntry> Extends(ImmutableList<BalancedEntry> entries, int from, int to, long amount)
    {
        Spec.Requires(amount > 0 && amount < 1_000_000, "A sensible amount.");
        Spec.Requires(Spec.ForAll(0, entries.Count, k => entries[k] != null), "No missing lines.");
        Spec.Requires(Spec.Sum(0, entries.Count, k => (decimal)entries[k].Units) == 0m, "It balanced before.");
        Spec.Ensures<ImmutableList<BalancedEntry>>(r => Spec.Sum(0, r.Count, k => (decimal)r[k].Units) == 0m, "It still balances.");
        return entries.Add(new BalancedEntry(to, amount)).Add(new BalancedEntry(from, -amount));
    }
}
