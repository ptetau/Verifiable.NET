// Posting subtracts the amount from the balance but adds it to the entries, so the balance is no longer their sum.
// @expect: rejected
// @witness: Corpus.Calls.R3SumLedgerWrong.Post(new Corpus.Calls.R3LedgerW(System.Collections.Immutable.ImmutableArray<long>.Empty, 0), 5)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Calls;

public sealed record R3LedgerW(ImmutableArray<long> Entries, long Balance);

[Verifiable]
public static class R3SumLedgerWrong
{
    public static R3LedgerW Post(R3LedgerW ledger, long amount)
    {
        Spec.Requires(ledger is not null && !ledger.Entries.IsDefault && ledger.Entries.Length < 1000, "A ledger with room.");
        Spec.Requires((decimal)ledger.Balance == Spec.Sum(0, ledger.Entries.Length, k => (decimal)ledger.Entries[k]), "Balanced.");
        Spec.Requires(amount >= -1_000_000 && amount <= 1_000_000 && ledger.Balance >= -1_000_000_000 && ledger.Balance <= 1_000_000_000, "Bounded.");
        Spec.Ensures<R3LedgerW>(r => r is not null && !r.Entries.IsDefault &&
            (decimal)r.Balance == Spec.Sum(0, r.Entries.Length, k => (decimal)r.Entries[k]), "Still balanced.");
        return new R3LedgerW(ledger.Entries.Add(amount), ledger.Balance - amount);
    }
}
