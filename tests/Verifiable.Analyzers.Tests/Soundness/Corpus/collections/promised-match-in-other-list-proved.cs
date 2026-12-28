// Promised (decision 0018): every item in one list has a match in another.
// @expect: proved
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public sealed record MatchAccount(int Id);

[Verifiable]
public sealed record MatchEntry(int Account, long Units);

[Verifiable]
public static class PromisedMatch
{
    public static bool AllKnown(ImmutableList<MatchEntry> entries, ImmutableList<MatchAccount> accounts)
    {
        Spec.Ensures<bool>(
            r => r == Spec.ForAll(0, entries.Count, i => Spec.Exists(0, accounts.Count, j => accounts[j].Id == entries[i].Account)), "An account for every line.");
        return entries.All(e => accounts.Any(a => a.Id == e.Account));
    }

    public static bool AllContained(ImmutableList<int> items, ImmutableList<int> known)
    {
        Spec.Ensures<bool>(r => r == Spec.ForAll(0, items.Count, i => Spec.Exists(0, known.Count, j => known[j] == items[i])), "A match for every item.");
        return items.All(x => known.Contains(x));
    }

    public static Result<ImmutableList<MatchEntry>, string> Post(ImmutableList<MatchEntry> ledger, ImmutableList<MatchEntry> entries, ImmutableList<MatchAccount> accounts)
    {
        Spec.Requires(Spec.ForAll(0, ledger.Count, i => Spec.Exists(0, accounts.Count, j => accounts[j].Id == ledger[i].Account)), "Every line in the ledger has an account.");
        Spec.Ensures<Result<ImmutableList<MatchEntry>, string>>(
            r => !r.IsSuccess || Spec.ForAll(0, r.Value.Count, i => Spec.Exists(0, accounts.Count, j => accounts[j].Id == r.Value[i].Account)),
            "Every line in the new ledger has an account.");
        if (entries.Count == 0) return Result<ImmutableList<MatchEntry>, string>.Fail("Nothing to post.");
        if (!entries.All(e => accounts.Any(a => a.Id == e.Account))) return Result<ImmutableList<MatchEntry>, string>.Fail("Unknown account.");
        return Result<ImmutableList<MatchEntry>, string>.Ok(ledger.AddRange(entries));
    }
}
