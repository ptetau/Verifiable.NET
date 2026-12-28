// Each balance is taken from the next account, so it is not the sum of the account's own lines.
// @expect: rejected
// @witness: Corpus.Collections.BalanceOfTheNextAccount.Run()
using System;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public sealed record NextEntry(int Account, long Units);

[Verifiable]
public static class BalanceOfTheNextAccount
{
    public static decimal Balance(ImmutableList<NextEntry> entries, int account)
    {
        Spec.Ensures<decimal>(
            r => r == Spec.Sum(0, entries.Count, k => entries[k].Account == account ? (decimal)entries[k].Units : 0m),
            "The balance is the sum of the account's own lines.");
        Int128 total = 0;
        for (var i = 0; i < entries.Count; i++)
        {
            Spec.LoopInvariant(i >= 0 && i <= entries.Count, "In range.");
            Spec.LoopInvariant(total >= (Int128)long.MinValue * i && total <= (Int128)long.MaxValue * i, "Each line adds at most a long.");
            Spec.LoopInvariant(
                (decimal)total == Spec.Sum(0, i, k => entries[k].Account == account ? (decimal)entries[k].Units : 0m), "The sum so far.");
            Spec.Decreases(entries.Count - i, "One line fewer each time.");
            if (entries[i].Account == account) total += entries[i].Units;
        }

        return (decimal)total;
    }

    public static ImmutableList<decimal> Balances(ImmutableList<NextEntry> entries, int accounts)
    {
        Spec.Requires(accounts >= 0, "Accounts are numbered from 0.");
        Spec.Ensures<ImmutableList<decimal>>(r => r.Count == accounts, "One balance for each account.");
        Spec.Ensures<ImmutableList<decimal>>(
            r => Spec.ForAll(0, r.Count, a => r[a] == Spec.Sum(0, entries.Count, k => entries[k].Account == a ? (decimal)entries[k].Units : 0m)),
            "Every balance is the sum of the account's own lines.");
        var balances = ImmutableList<decimal>.Empty;
        for (var account = 0; account < accounts; account++)
        {
            Spec.LoopInvariant(account >= 0 && account <= accounts && balances.Count == account, "One balance so far for each account.");
            Spec.LoopInvariant(
                Spec.ForAll(0, balances.Count, a => balances[a] == Spec.Sum(0, entries.Count, k => entries[k].Account == a ? (decimal)entries[k].Units : 0m)),
                "Every balance so far is right.");
            Spec.Decreases(accounts - account, "One account fewer each time.");
            balances = balances.Add(Balance(entries, account + 1));
        }

        return balances;
    }

    public static ImmutableList<decimal> Run() => Balances([new NextEntry(0, 5), new NextEntry(1, 7)], 1);
}
