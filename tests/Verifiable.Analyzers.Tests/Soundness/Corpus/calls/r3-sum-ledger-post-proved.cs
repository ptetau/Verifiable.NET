// Posting an entry keeps the balance equal to the sum of the entries: the new entries agree with the old ones below the
// old length (the frame lemma), and one unfolding adds the new entry. A decimal sum of long terms cannot overflow.
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Calls;

public sealed record R3Ledger(ImmutableArray<long> Entries, long Balance);

[Verifiable]
public static class R3SumLedger
{
    public static R3Ledger Post(R3Ledger ledger, long amount)
    {
        Spec.Requires(ledger is not null && !ledger.Entries.IsDefault && ledger.Entries.Length < 1000, "A ledger with room.");
        Spec.Requires((decimal)ledger.Balance == Spec.Sum(0, ledger.Entries.Length, k => (decimal)ledger.Entries[k]), "Balanced.");
        Spec.Requires(amount >= -1_000_000 && amount <= 1_000_000 && ledger.Balance >= -1_000_000_000 && ledger.Balance <= 1_000_000_000, "Bounded.");
        Spec.Ensures<R3Ledger>(r => r is not null && !r.Entries.IsDefault &&
            (decimal)r.Balance == Spec.Sum(0, r.Entries.Length, k => (decimal)r.Entries[k]), "Still balanced.");
        return new R3Ledger(ledger.Entries.Add(amount), ledger.Balance + amount);
    }
}
