using System.Collections.Generic;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace AccountingApp.Shared;

[Verifiable]
public static class LedgerEngine
{
    public static bool BalanceWithinCapacity(Account account) =>
        account.Balance >= -Limits.Balance && account.Balance <= Limits.Balance;

    public static decimal SignedBalanceDelta(AccountType kind, EntrySide side, decimal amount)
    {
        Spec.Ensures<decimal>(result => result == amount || result == -amount, "The delta is the amount, added or taken away.");
        Spec.Ensures<decimal>(
            result => result == (
                (kind == AccountType.Asset || kind == AccountType.Expense)
                    ? (side == EntrySide.Debit ? amount : -amount)
                    : (side == EntrySide.Credit ? amount : -amount)),
            "Asset and expense balances grow on a debit and shrink on a credit; liability, equity and revenue balances do the opposite.");
        if (kind == AccountType.Asset || kind == AccountType.Expense)
        {
            return side == EntrySide.Debit ? amount : -amount;
        }
        return side == EntrySide.Credit ? amount : -amount;
    }

    public static LedgerState PostCheckedAssetTransfer(
        LedgerState state,
        AccountId from,
        AccountId to,
        PositiveAmount amount,
        string memo,
        UnixTimestamp now)
    {
        Spec.Requires(
            from != to && state.Accounts.ContainsKey(from) && state.Accounts.ContainsKey(to) && state.Accounts[from].Balance >= amount &&
            state.NextEntryId < int.MaxValue &&
            state.Accounts[to].Balance + amount <= Limits.Balance && state.TotalDebits + amount <= Limits.Total && state.TotalCredits + amount <= Limits.Total,
            "Transfers require two distinct existing accounts, enough balance in the source account to avoid overdraft, a journal entry id left to use, and room in the destination balance and the ledger totals.");
        Spec.Ensures<LedgerState>(
            result => result.Accounts.ContainsKey(from) && result.Accounts[from].Balance >= 0m,
            "After the transfer, the source account remains non-negative.");
        Spec.Ensures<LedgerState>(
            result => result.TotalDebits == result.TotalCredits,
            "Total debits still equal total credits across the ledger.");
        Spec.Ensures<LedgerState>(
            result => result.TotalDebits == state.TotalDebits + amount,
            "Total debits grow by the exact transfer amount.");

        var fromAcc = state.Accounts[from];
        var toAcc = state.Accounts[to];

        var updatedFrom = new Account(
            fromAcc.Id,
            fromAcc.Name,
            fromAcc.Kind,
            fromAcc.Currency,
            fromAcc.Balance - amount,
            fromAcc.AllowOverdraft);
        var updatedTo = new Account(
            toAcc.Id,
            toAcc.Name,
            toAcc.Kind,
            toAcc.Currency,
            toAcc.Balance + amount,
            toAcc.AllowOverdraft);
        var nextAccounts = state.Accounts
            .SetItem(from, updatedFrom)
            .SetItem(to, updatedTo);

        var debitLine = new JournalLine(to, EntrySide.Debit, amount);
        var creditLine = new JournalLine(from, EntrySide.Credit, amount);
        var lines = ImmutableList<JournalLine>.Empty.Add(debitLine).Add(creditLine);

        var entryTotal = PositiveDecimal.From(amount);
        var entry = new PostedJournalEntry(
            state.NextEntryId,
            lines,
            entryTotal,
            entryTotal,
            memo,
            now,
            false,
            null);

        return new LedgerState(
            nextAccounts,
            state.Journal.Add(entry),
            JournalEntryId.From(state.NextEntryId + 1),
            NonNegativeDecimal.From(state.TotalDebits + amount),
            NonNegativeDecimal.From(state.TotalCredits + amount));
    }

    [InboundPort]
    public static LedgerTransition OpenAccount(
        LedgerState state,
        AccountId id,
        AccountName name,
        AccountType kind,
        CurrencyCode currency,
        bool allowOverdraft)
    {
        Spec.Ensures<LedgerTransition>(
            result => !result.IsSuccess || (result.State.TotalDebits == state.TotalDebits && result.State.TotalCredits == state.TotalCredits),
            "Opening an account preserves total debits and credits.");
        Spec.Ensures<LedgerTransition>(
            result => result.IsSuccess || result.State == state,
            "A rejected OpenAccount leaves the ledger unchanged.");

        if (state.Accounts.ContainsKey(id))
        {
            return new LedgerTransition(state, false, "Account already exists.", null);
        }

        var acc = new Account(id, name, kind, currency, 0m, allowOverdraft);
        var nextState = new LedgerState(
            state.Accounts.Add(id, acc),
            state.Journal,
            state.NextEntryId,
            state.TotalDebits,
            state.TotalCredits);
        return new LedgerTransition(nextState, true, null, null);
    }

    [InboundPort]
    public static LedgerTransition PostTransfer(
        LedgerState state,
        AccountId from,
        AccountId to,
        PositiveAmount amount,
        string memo,
        UnixTimestamp now)
    {
        Spec.Ensures<LedgerTransition>(
            result => result.State.TotalDebits == result.State.TotalCredits,
            "Every transfer keeps total debits equal to total credits.");
        Spec.Ensures<LedgerTransition>(
            result => !result.IsSuccess || result.State.TotalDebits == state.TotalDebits + amount,
            "A successful transfer increases total debits by the exact transfer amount.");
        Spec.Ensures<LedgerTransition>(
            result => result.IsSuccess || result.State == state,
            "A rejected transfer leaves the ledger completely unchanged.");

        if (from == to)
        {
            return new LedgerTransition(state, false, "Source and destination accounts must differ.", null);
        }

        if (!state.Accounts.ContainsKey(from) || !state.Accounts.ContainsKey(to))
        {
            return new LedgerTransition(state, false, "Account not found.", null);
        }

        var fromAcc = state.Accounts[from];
        var toAcc = state.Accounts[to];

        if (fromAcc.Currency != toAcc.Currency)
        {
            return new LedgerTransition(state, false, "Currency mismatch between accounts.", null);
        }

        if (!BalanceWithinCapacity(fromAcc) || !BalanceWithinCapacity(toAcc))
        {
            return new LedgerTransition(state, false, "An account balance is outside the ledger's capacity.", null);
        }

        var fromDelta = SignedBalanceDelta(fromAcc.Kind, EntrySide.Credit, amount);
        var toDelta = SignedBalanceDelta(toAcc.Kind, EntrySide.Debit, amount);
        var newFromBalance = fromAcc.Balance + fromDelta;
        var newToBalance = toAcc.Balance + toDelta;

        if (newFromBalance < -Limits.Balance || newFromBalance > Limits.Balance || newToBalance < -Limits.Balance || newToBalance > Limits.Balance ||
            state.TotalDebits + amount > Limits.Total || state.TotalCredits + amount > Limits.Total)
        {
            return new LedgerTransition(state, false, "The ledger's capacity would be exceeded.", null);
        }

        if (!fromAcc.AllowOverdraft && newFromBalance < 0m)
        {
            return new LedgerTransition(state, false, "Insufficient funds in source account.", null);
        }

        if (!toAcc.AllowOverdraft && newToBalance < 0m)
        {
            return new LedgerTransition(state, false, "Overdraft guard violated on destination account.", null);
        }

        var nextAccounts = state.Accounts
            .SetItem(from, new Account(
                fromAcc.Id,
                fromAcc.Name,
                fromAcc.Kind,
                fromAcc.Currency,
                newFromBalance,
                fromAcc.AllowOverdraft))
            .SetItem(to, new Account(toAcc.Id, toAcc.Name, toAcc.Kind, toAcc.Currency, newToBalance, toAcc.AllowOverdraft));

        var lines = ImmutableList<JournalLine>.Empty
            .Add(new JournalLine(to, EntrySide.Debit, amount))
            .Add(new JournalLine(from, EntrySide.Credit, amount));

        var entryTotal = PositiveDecimal.From(amount);
        var entry = new PostedJournalEntry(
            state.NextEntryId,
            lines,
            entryTotal,
            entryTotal,
            memo,
            now,
            false,
            null);

        if (state.NextEntryId == int.MaxValue)
        {
            return new LedgerTransition(state, false, "The journal is full: no journal entry id is left.", null);
        }

        var nextState = new LedgerState(
            nextAccounts,
            state.Journal.Add(entry),
            JournalEntryId.From(state.NextEntryId + 1),
            NonNegativeDecimal.From(state.TotalDebits + amount),
            NonNegativeDecimal.From(state.TotalCredits + amount));

        return new LedgerTransition(nextState, true, null, entry.Id);
    }

    [InboundPort]
    public static LedgerTransition PostFeeSplitTransfer(
        LedgerState state,
        AccountId from,
        AccountId to,
        AccountId feeAccount,
        PositiveAmount grossAmount,
        PositiveAmount feeAmount,
        string memo,
        UnixTimestamp now)
    {
        Spec.Ensures<LedgerTransition>(
            result => result.State.TotalDebits == result.State.TotalCredits,
            "Every 3-leg fee-split transfer keeps total debits equal to total credits.");
        Spec.Ensures<LedgerTransition>(
            result => !result.IsSuccess || result.State.TotalDebits == state.TotalDebits + grossAmount,
            "A successful fee-split transfer increases total debits by the exact gross amount.");
        Spec.Ensures<LedgerTransition>(
            result => result.IsSuccess || result.State == state,
            "A rejected fee-split transfer leaves the ledger completely unchanged.");

        if (from == to || from == feeAccount || to == feeAccount)
        {
            return new LedgerTransition(state, false, "Source, recipient, and fee accounts must all differ.", null);
        }

        if (!state.Accounts.ContainsKey(from) || !state.Accounts.ContainsKey(to) || !state.Accounts.ContainsKey(feeAccount))
        {
            return new LedgerTransition(state, false, "One or more accounts were not found.", null);
        }

        var netDec = grossAmount - feeAmount;
        if (netDec <= 0m)
        {
            return new LedgerTransition(state, false, "Fee must be strictly less than gross transfer amount.", null);
        }

        var fromAcc = state.Accounts[from];
        var toAcc = state.Accounts[to];
        var feeAcc = state.Accounts[feeAccount];

        if (fromAcc.Currency != toAcc.Currency || fromAcc.Currency != feeAcc.Currency)
        {
            return new LedgerTransition(state, false, "All three accounts in a fee-split transfer must share a currency.", null);
        }

        if (!BalanceWithinCapacity(fromAcc) || !BalanceWithinCapacity(toAcc) || !BalanceWithinCapacity(feeAcc))
        {
            return new LedgerTransition(state, false, "An account balance is outside the ledger's capacity.", null);
        }

        var netAmount = PositiveAmount.From(netDec);
        var fromDelta = SignedBalanceDelta(fromAcc.Kind, EntrySide.Credit, grossAmount);
        var toDelta = SignedBalanceDelta(toAcc.Kind, EntrySide.Debit, netAmount);
        var feeDelta = SignedBalanceDelta(feeAcc.Kind, EntrySide.Debit, feeAmount);

        var newFromBalance = fromAcc.Balance + fromDelta;
        var newToBalance = toAcc.Balance + toDelta;
        var newFeeBalance = feeAcc.Balance + feeDelta;

        if (newFromBalance < -Limits.Balance || newFromBalance > Limits.Balance || newToBalance < -Limits.Balance || newToBalance > Limits.Balance ||
            newFeeBalance < -Limits.Balance || newFeeBalance > Limits.Balance ||
            state.TotalDebits + grossAmount > Limits.Total || state.TotalCredits + grossAmount > Limits.Total)
        {
            return new LedgerTransition(state, false, "The ledger's capacity would be exceeded.", null);
        }

        if (!fromAcc.AllowOverdraft && newFromBalance < 0m)
        {
            return new LedgerTransition(state, false, "Insufficient funds in source account for gross amount.", null);
        }

        if ((!toAcc.AllowOverdraft && newToBalance < 0m) || (!feeAcc.AllowOverdraft && newFeeBalance < 0m))
        {
            return new LedgerTransition(state, false, "Overdraft guard violated on destination or fee account.", null);
        }

        var nextAccounts = state.Accounts
            .SetItem(from, new Account(
                fromAcc.Id,
                fromAcc.Name,
                fromAcc.Kind,
                fromAcc.Currency,
                newFromBalance,
                fromAcc.AllowOverdraft))
            .SetItem(to, new Account(toAcc.Id, toAcc.Name, toAcc.Kind, toAcc.Currency, newToBalance, toAcc.AllowOverdraft))
            .SetItem(feeAccount, new Account(feeAcc.Id, feeAcc.Name, feeAcc.Kind, feeAcc.Currency, newFeeBalance, feeAcc.AllowOverdraft));

        var lines = ImmutableList<JournalLine>.Empty
            .Add(new JournalLine(to, EntrySide.Debit, netAmount))
            .Add(new JournalLine(feeAccount, EntrySide.Debit, feeAmount))
            .Add(new JournalLine(from, EntrySide.Credit, grossAmount));

        var entryTotal = PositiveDecimal.From(grossAmount);
        var entry = new PostedJournalEntry(
            state.NextEntryId,
            lines,
            entryTotal,
            entryTotal,
            memo,
            now,
            false,
            null);

        if (state.NextEntryId == int.MaxValue)
        {
            return new LedgerTransition(state, false, "The journal is full: no journal entry id is left.", null);
        }

        var nextState = new LedgerState(
            nextAccounts,
            state.Journal.Add(entry),
            JournalEntryId.From(state.NextEntryId + 1),
            NonNegativeDecimal.From(state.TotalDebits + grossAmount),
            NonNegativeDecimal.From(state.TotalCredits + grossAmount));

        return new LedgerTransition(nextState, true, null, entry.Id);
    }

    public static TrialBalanceSummary ComputeTrialBalance(ImmutableList<Account> accounts)
    {
        Spec.Requires(accounts.Count <= 1000000000, "A snapshot is far smaller than a billion accounts, so the totals cannot overflow decimal.");
        Spec.Ensures<TrialBalanceSummary>(
            result => result.AccountCount == accounts.Count,
            "Trial balance visits every account in the snapshot once.");
        Spec.Ensures<TrialBalanceSummary>(
            result => result.AssetExpenseTotal == Spec.Sum(0, accounts.Count, k => IsDebitNormal(accounts[k].Kind) ? CountedBalance(accounts[k].Balance) : 0m),
            "The asset and expense total is the sum of those accounts' in-capacity balances.");
        Spec.Ensures<TrialBalanceSummary>(
            result => result.LiabilityEquityRevenueTotal == Spec.Sum(0, accounts.Count, k => IsDebitNormal(accounts[k].Kind) ? 0m : CountedBalance(accounts[k].Balance)),
            "The liability, equity and revenue total is the sum of the other accounts' in-capacity balances.");

        decimal assetExpense = 0m;
        decimal creditNormal = 0m;
        var i = 0;

        while (i < accounts.Count)
        {
            Spec.LoopInvariant(i >= 0 && i <= accounts.Count && assetExpense >= -Limits.Balance * i && assetExpense <= Limits.Balance * i && creditNormal >= -Limits.Balance * i && creditNormal <= Limits.Balance * i, "Loop index stays within accounts list and the running totals are bounded by the accounts seen so far.");
            Spec.LoopInvariant(
                assetExpense == Spec.Sum(0, i, k => IsDebitNormal(accounts[k].Kind) ? CountedBalance(accounts[k].Balance) : 0m),
                "assetExpense is the sum over the debit-normal accounts before i.");
            Spec.LoopInvariant(
                creditNormal == Spec.Sum(0, i, k => IsDebitNormal(accounts[k].Kind) ? 0m : CountedBalance(accounts[k].Balance)),
                "creditNormal is the sum over the credit-normal accounts before i.");
            Spec.Decreases(accounts.Count - i, "Remaining accounts shrink by one on each iteration.");

            var acc = accounts[i];
            var balance = CountedBalance(acc.Balance);
            if (IsDebitNormal(acc.Kind))
            {
                assetExpense = assetExpense + balance;
            }
            else
            {
                creditNormal = creditNormal + balance;
            }

            i = i + 1;
        }

        return new TrialBalanceSummary(assetExpense, creditNormal, accounts.Count);
    }

    /// <summary>Asset and expense accounts are debit-normal; the others are credit-normal.</summary>
    public static bool IsDebitNormal(AccountType kind) =>
        kind == AccountType.Asset || kind == AccountType.Expense;

    /// <summary>A balance outside the ledger's capacity cannot occur in a valid ledger; it is left out of the totals.</summary>
    public static decimal CountedBalance(decimal balance) =>
        balance >= -Limits.Balance && balance <= Limits.Balance ? balance : 0m;

    public static EntryTotals SumEntrySides(ImmutableList<JournalLine> lines)
    {
        Spec.Requires(lines.Count <= 1000000000, "An entry has far fewer than a billion lines, so the sums stay within the ledger's total capacity.");
        Spec.Ensures<EntryTotals>(
            result => result.DebitTotal == Spec.Sum(0, lines.Count, k => lines[k].Amount > 0m && lines[k].Side == EntrySide.Debit ? lines[k].Amount : 0m),
            "The debit total is the sum of the debit lines.");
        Spec.Ensures<EntryTotals>(
            result => result.CreditTotal == Spec.Sum(0, lines.Count, k => lines[k].Amount > 0m && lines[k].Side != EntrySide.Debit ? lines[k].Amount : 0m),
            "The credit total is the sum of the credit lines.");
        var debits = 0m;
        var credits = 0m;
        var i = 0;
        while (i < lines.Count)
        {
            Spec.LoopInvariant(i >= 0 && i <= lines.Count && debits >= 0m && credits >= 0m && debits <= 1000000000m * i && credits <= 1000000000m * i, "Index stays in range, running sums never go negative and are bounded by the lines seen so far.");
            Spec.LoopInvariant(
                debits == Spec.Sum(0, i, k => lines[k].Amount > 0m && lines[k].Side == EntrySide.Debit ? lines[k].Amount : 0m) &&
                credits == Spec.Sum(0, i, k => lines[k].Amount > 0m && lines[k].Side != EntrySide.Debit ? lines[k].Amount : 0m),
                "debits and credits are the sums of the debit and credit lines before i.");
            Spec.Decreases(lines.Count - i, "Remaining journal lines shrink by one on each iteration.");

            var line = lines[i];
            if (line.Amount > 0m)
            {
                if (line.Side == EntrySide.Debit)
                {
                    debits = debits + line.Amount;
                }
                else
                {
                    credits = credits + line.Amount;
                }
            }
            i = i + 1;
        }
        return new EntryTotals(NonNegativeDecimal.From(debits), NonNegativeDecimal.From(credits));
    }

    public static AccountUpdateOutcome ApplyLinesToAccounts(
        ImmutableDictionary<AccountId, Account> accounts,
        ImmutableList<JournalLine> lines,
        CurrencyCode expectedCurrency)
    {
        Spec.Requires(accounts.KeyComparer == EqualityComparer<AccountId>.Default && accounts.ValueComparer == EqualityComparer<Account>.Default,
            "Accounts are keyed and compared with the default comparers.");
        var cur = accounts;
        var i = 0;
        while (i < lines.Count)
        {
            Spec.LoopInvariant(i >= 0 && i <= lines.Count, "Loop index stays within the journal lines collection.");
            Spec.LoopInvariant(cur.KeyComparer == EqualityComparer<AccountId>.Default && cur.ValueComparer == EqualityComparer<Account>.Default,
                "The updated accounts keep the default comparers.");
            Spec.Decreases(lines.Count - i, "Remaining lines shrink by one on each iteration.");

            var line = lines[i];
            if (!cur.ContainsKey(line.AccountId))
            {
                return new AccountUpdateOutcome(accounts, false, "Account referenced in journal line does not exist.");
            }

            var acc = cur[line.AccountId];
            if (acc.Currency != expectedCurrency)
            {
                return new AccountUpdateOutcome(accounts, false, "Journal entry mixes currencies.");
            }

            if (!BalanceWithinCapacity(acc))
            {
                return new AccountUpdateOutcome(accounts, false, "An account balance is outside the ledger's capacity.");
            }

            var nextBal = acc.Balance + SignedBalanceDelta(acc.Kind, line.Side, line.Amount);
            if (nextBal < -Limits.Balance || nextBal > Limits.Balance)
            {
                return new AccountUpdateOutcome(accounts, false, "The ledger's capacity would be exceeded.");
            }

            if (!acc.AllowOverdraft && nextBal < 0m)
            {
                return new AccountUpdateOutcome(accounts, false, "Overdraft guard violated on account.");
            }

            cur = cur.SetItem(line.AccountId, new Account(acc.Id, acc.Name, acc.Kind, acc.Currency, nextBal, acc.AllowOverdraft));
            i = i + 1;
        }

        return new AccountUpdateOutcome(cur, true, null);
    }

    [InboundPort]
    public static LedgerTransition PostBalancedEntry(
        LedgerState state,
        ImmutableList<JournalLine> lines,
        string memo,
        UnixTimestamp now)
    {
        Spec.Ensures<LedgerTransition>(
            result => result.State.TotalDebits == result.State.TotalCredits,
            "Any multi-line entry leaves total debits equal to total credits.");
        Spec.Ensures<LedgerTransition>(
            result => result.IsSuccess || result.State == state,
            "A rejected entry leaves the ledger completely unchanged.");

        if (lines.Count < 2)
        {
            return new LedgerTransition(state, false, "Journal entry requires at least 2 lines.", null);
        }

        var firstAccountId = lines[0].AccountId;
        if (!state.Accounts.ContainsKey(firstAccountId))
        {
            return new LedgerTransition(state, false, "Primary account does not exist.", null);
        }

        if (lines.Count > 1000000000)
        {
            return new LedgerTransition(state, false, "Journal entry has too many lines.", null);
        }

        var totals = SumEntrySides(lines);
        if (totals.DebitTotal <= 0m || totals.DebitTotal != totals.CreditTotal)
        {
            return new LedgerTransition(state, false, "Journal entry debits and credits must balance and be positive.", null);
        }

        var currency = state.Accounts[firstAccountId].Currency;
        var applied = ApplyLinesToAccounts(state.Accounts, lines, currency);
        if (!applied.IsSuccess)
        {
            return new LedgerTransition(state, false, applied.Error, null);
        }

        if (state.TotalDebits + totals.DebitTotal > Limits.Total || state.TotalCredits + totals.CreditTotal > Limits.Total)
        {
            return new LedgerTransition(state, false, "The ledger's capacity would be exceeded.", null);
        }

        var entry = new PostedJournalEntry(
            state.NextEntryId,
            lines,
            PositiveDecimal.From(totals.DebitTotal),
            PositiveDecimal.From(totals.CreditTotal),
            memo,
            now,
            false,
            null);

        if (state.NextEntryId == int.MaxValue)
        {
            return new LedgerTransition(state, false, "The journal is full: no journal entry id is left.", null);
        }

        var nextState = new LedgerState(
            applied.Accounts,
            state.Journal.Add(entry),
            JournalEntryId.From(state.NextEntryId + 1),
            NonNegativeDecimal.From(state.TotalDebits + totals.DebitTotal),
            NonNegativeDecimal.From(state.TotalCredits + totals.CreditTotal));

        return new LedgerTransition(nextState, true, null, entry.Id);
    }

    public static int FindJournalIndex(ImmutableList<PostedJournalEntry> journal, JournalEntryId entryId)
    {
        Spec.Ensures<int>(result => result >= -1 && result < journal.Count, "Returns either -1 (not found) or a valid index into the journal list.");
        Spec.Ensures<int>(
            result => (result == -1 || journal[result].Id == entryId)
                && Spec.ForAll(0, journal.Count, k => journal[k].Id != entryId || (result != -1 && k >= result)),
            "Returns -1 only when no entry has the id; otherwise the index of the first entry with that id.");

        var i = 0;
        while (i < journal.Count)
        {
            Spec.LoopInvariant(i >= 0 && i <= journal.Count && Spec.ForAll(0, i, k => journal[k].Id != entryId), "Search index stays within [0, journal.Count] and no entry before it has the id.");
            Spec.Decreases(journal.Count - i, "Remaining journal entries to inspect shrink by one per step.");

            if (journal[i].Id == entryId)
            {
                return i;
            }
            i = i + 1;
        }
        return -1;
    }

    public static ImmutableList<JournalLine> FlipEntryLines(ImmutableList<JournalLine> lines)
    {
        Spec.Ensures<ImmutableList<JournalLine>>(result => result.Count == lines.Count, "Flipping debit/credit sides preserves the exact number of lines.");
        Spec.Ensures<ImmutableList<JournalLine>>(result => Spec.ForAll(0, lines.Count, k => result[k].AccountId == lines[k].AccountId && result[k].Amount == lines[k].Amount && result[k].Side == (lines[k].Side == EntrySide.Debit ? EntrySide.Credit : EntrySide.Debit)), "Every line keeps its account and amount and takes the opposite side.");

        var flipped = ImmutableList<JournalLine>.Empty;
        var i = 0;
        while (i < lines.Count)
        {
            Spec.LoopInvariant(i >= 0 && i <= lines.Count && flipped.Count == i && Spec.ForAll(0, i, k => flipped[k].AccountId == lines[k].AccountId && flipped[k].Amount == lines[k].Amount && flipped[k].Side == (lines[k].Side == EntrySide.Debit ? EntrySide.Credit : EntrySide.Debit)), "Flipped output length matches loop index i within bounds, and each flipped line so far keeps its account and amount and has the opposite side.");
            Spec.Decreases(lines.Count - i, "Remaining lines shrink by one on each iteration.");

            var line = lines[i];
            var oppSide = line.Side == EntrySide.Debit ? EntrySide.Credit : EntrySide.Debit;
            flipped = flipped.Add(line with { Side = oppSide });
            i = i + 1;
        }
        return flipped;
    }

    [InboundPort]
    public static LedgerTransition ReverseEntry(
        LedgerState state,
        JournalEntryId entryId,
        UnixTimestamp now)
    {
        Spec.Ensures<LedgerTransition>(
            result => result.State.TotalDebits == result.State.TotalCredits,
            "Reversing an entry keeps total debits equal to total credits.");
        Spec.Ensures<LedgerTransition>(
            result => result.IsSuccess || result.State == state,
            "A rejected reversal leaves the ledger completely unchanged.");

        var idx = FindJournalIndex(state.Journal, entryId);
        if (idx < 0)
        {
            return new LedgerTransition(state, false, "Journal entry not found.", null);
        }

        var orig = state.Journal[idx];
        if (orig.IsReversed)
        {
            return new LedgerTransition(state, false, "Journal entry has already been reversed.", null);
        }

        if (orig.Lines.Count < 2)
        {
            return new LedgerTransition(state, false, "Original journal entry is invalid.", null);
        }

        var firstAccId = orig.Lines[0].AccountId;
        if (!state.Accounts.ContainsKey(firstAccId))
        {
            return new LedgerTransition(state, false, "Original account not found.", null);
        }

        var flippedLines = FlipEntryLines(orig.Lines);
        var currency = state.Accounts[firstAccId].Currency;
        var applied = ApplyLinesToAccounts(state.Accounts, flippedLines, currency);
        if (!applied.IsSuccess)
        {
            return new LedgerTransition(state, false, applied.Error, null);
        }

        if (state.TotalDebits + orig.EntryCreditTotal > Limits.Total || state.TotalCredits + orig.EntryDebitTotal > Limits.Total)
        {
            return new LedgerTransition(state, false, "The ledger's capacity would be exceeded.", null);
        }

        var reversalEntry = new PostedJournalEntry(
            state.NextEntryId,
            flippedLines,
            orig.EntryCreditTotal,
            orig.EntryDebitTotal,
            ReversalDescription(orig.Id),
            now,
            false,
            orig.Id);

        var updatedJournal = state.Journal
            .SetItem(idx, new PostedJournalEntry(
                orig.Id,
                orig.Lines,
                orig.EntryDebitTotal,
                orig.EntryCreditTotal,
                orig.Memo,
                orig.PostedAt,
                isReversed: true,
                orig.ReversesEntryId))
            .Add(reversalEntry);

        if (state.NextEntryId == int.MaxValue)
        {
            return new LedgerTransition(state, false, "The journal is full: no journal entry id is left.", null);
        }

        var nextState = new LedgerState(
            applied.Accounts,
            updatedJournal,
            JournalEntryId.From(state.NextEntryId + 1),
            NonNegativeDecimal.From(state.TotalDebits + orig.EntryCreditTotal),
            NonNegativeDecimal.From(state.TotalCredits + orig.EntryDebitTotal));

        return new LedgerTransition(nextState, true, null, reversalEntry.Id);
    }

    [Unverifiable]
    public static PendingLedgerCommit CreatePendingCommit(
        CommandId commandId,
        string operationKind,
        LedgerState nextState,
        Account? openedAccount,
        PostedJournalEntry? appendedEntry,
        JournalEntryId? reversedEntryId,
        UnixTimestamp timestamp) =>
        new(commandId, operationKind, nextState, openedAccount, appendedEntry, reversedEntryId, timestamp);

    /// <summary>
    /// The description of a reversal entry. Formatting an <c>int</c> uses the current culture for its minus sign only, and
    /// a journal entry id is at least 1, so the text is the same on every machine: trusted as <c>[PureAxiom]</c>, since
    /// the prover does not model number formatting.
    /// </summary>
    [PureAxiom]
    private static string ReversalDescription(JournalEntryId id) => "Reversal of #" + id.Value;
}

[Verifiable]
public static class LedgerUiEngine
{
    [Unverifiable]
    public static (LedgerUiState State, UnsentLedgerCommand Command) OnSubmitOpenAccount(
        LedgerUiState state,
        OpenAccountHttpRequest req,
        CommandId commandId)
    {
        var next = state with { IsSyncing = true, PendingCommandId = commandId, StatusText = "Syncing...", LastError = null };
        var cmd = new UnsentLedgerCommand(commandId, "open", req with { CommandId = commandId.Value }, null, null, null);
        return (next, cmd);
    }

    [Unverifiable]
    public static (LedgerUiState State, UnsentLedgerCommand Command) OnSubmitTransfer(
        LedgerUiState state,
        PostTransferHttpRequest req,
        CommandId commandId)
    {
        var next = state with { IsSyncing = true, PendingCommandId = commandId, StatusText = "Syncing...", LastError = null };
        var cmd = new UnsentLedgerCommand(commandId, "transfer", null, req with { CommandId = commandId.Value }, null, null);
        return (next, cmd);
    }

    [Unverifiable]
    public static (LedgerUiState State, UnsentLedgerCommand Command) OnSubmitReverse(
        LedgerUiState state,
        ReverseEntryHttpRequest req,
        CommandId commandId)
    {
        var next = state with { IsSyncing = true, PendingCommandId = commandId, StatusText = "Syncing...", LastError = null };
        var cmd = new UnsentLedgerCommand(commandId, "reverse", null, null, null, req with { CommandId = commandId.Value });
        return (next, cmd);
    }

    [Unverifiable]
    public static (LedgerUiState State, UnsentLedgerCommand Command) OnSubmitFeeSplit(
        LedgerUiState state,
        PostFeeSplitHttpRequest req,
        CommandId commandId)
    {
        var next = state with { IsSyncing = true, PendingCommandId = commandId, StatusText = "Syncing...", LastError = null };
        var cmd = new UnsentLedgerCommand(commandId, "fee-split", null, null, null, null, req with { CommandId = commandId.Value });
        return (next, cmd);
    }

    public static LedgerUiState OnCommitConfirmed(LedgerUiState state, LedgerCommitReceipt receipt)
    {
        Spec.Requires(
            state.IsSyncing && state.PendingCommandId.HasValue && receipt.CommandId == state.PendingCommandId.Value,
            "Confirmation receipts must match the currently syncing command ID.");
        Spec.Ensures<LedgerUiState>(
            result => !result.IsSyncing && !result.PendingCommandId.HasValue,
            "Confirming a commit clears syncing state and pending command ID.");

        return state with
        {
            State = receipt.State,
            IsSyncing = false,
            PendingCommandId = null,
            StatusText = "Saved",
            LastError = null
        };
    }

    public static LedgerUiState OnCommitFailed(LedgerUiState state, string error) =>
        state with
        {
            IsSyncing = false,
            PendingCommandId = null,
            StatusText = "Error",
            LastError = error
        };
}
