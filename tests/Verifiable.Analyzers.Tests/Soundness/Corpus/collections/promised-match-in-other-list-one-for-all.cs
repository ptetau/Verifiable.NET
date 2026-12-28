// One line with an account does not give every line one.
// @expect: rejected
// @witness: Corpus.Collections.OneMatchForAll.Run()
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public sealed record AnyAccount(int Id);

[Verifiable]
public sealed record AnyEntry(int Account, long Units);

[Verifiable]
public static class OneMatchForAll
{
    public static Result<ImmutableList<AnyEntry>, string> Post(ImmutableList<AnyEntry> ledger, ImmutableList<AnyEntry> entries, ImmutableList<AnyAccount> accounts)
    {
        Spec.Requires(Spec.ForAll(0, ledger.Count, i => Spec.Exists(0, accounts.Count, j => accounts[j].Id == ledger[i].Account)), "Every line in the ledger has an account.");
        Spec.Ensures<Result<ImmutableList<AnyEntry>, string>>(
            r => !r.IsSuccess || Spec.ForAll(0, r.Value.Count, i => Spec.Exists(0, accounts.Count, j => accounts[j].Id == r.Value[i].Account)),
            "Every line in the new ledger has an account.");
        if (entries.Count == 0) return Result<ImmutableList<AnyEntry>, string>.Fail("Nothing to post.");
        if (!entries.Any(e => accounts.Any(a => a.Id == e.Account))) return Result<ImmutableList<AnyEntry>, string>.Fail("Unknown account.");
        return Result<ImmutableList<AnyEntry>, string>.Ok(ledger.AddRange(entries));
    }

    public static Result<ImmutableList<AnyEntry>, string> Run() =>
        Post([], [new AnyEntry(1, 5), new AnyEntry(2, 5)], [new AnyAccount(1)]);
}
