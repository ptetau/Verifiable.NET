using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Verifiable.Contracts;

namespace AccountingApp.Shared;

/// <summary>Capacity limits. decimal arithmetic throws on overflow, so the ledger works within these bounds and rejects what would exceed them.</summary>
public static class Limits
{
    public const decimal Balance = 1000000000000000000m;
    public const decimal Total = 1000000000000000000000000000m;
}

[TypeAlias<int>("Every account ID must be at least 1.")]
public readonly partial record struct AccountId { public static bool IsValid(int value) => value >= 1; }

[TypeAlias<int>("Journal entry IDs start at 1 and increment monotonically.")]
public readonly partial record struct JournalEntryId { public static bool IsValid(int value) => value >= 1; }

[TypeAlias<decimal>("Line-item amounts must be strictly positive (up to 1,000,000,000) to avoid zero or overflowing postings.")]
public readonly partial record struct PositiveAmount { public static bool IsValid(decimal value) => value > 0m && value <= 1000000000m; }

[TypeAlias<decimal>("Running ledger totals cannot go negative.")]
public readonly partial record struct NonNegativeDecimal { public static bool IsValid(decimal value) => value >= 0m && value <= Limits.Total; }

[TypeAlias<decimal>("Entry totals must be strictly positive so zero-value entries never enter the journal.")]
public readonly partial record struct PositiveDecimal { public static bool IsValid(decimal value) => value > 0m && value <= Limits.Total; }

[TypeAlias<string>("Currency codes must be 3-letter ISO codes such as USD.")]
public readonly partial record struct CurrencyCode { public static bool IsValid(string value) => value is { Length: >= 3 and <= 3 }; }

[TypeAlias<string>("Account names must be between 1 and 100 characters.")]
public readonly partial record struct AccountName { public static bool IsValid(string value) => value is { Length: >= 1 and <= 100 }; }

[TypeAlias<long>("Ledger timestamps cannot be negative.")]
public readonly partial record struct UnixTimestamp { public static bool IsValid(long value) => value >= 0; }

[TypeAlias<Guid>("Every ledger command requires a non-empty UUID for idempotent persistence.")]
public readonly partial record struct CommandId { public static bool IsValid(Guid value) => value != Guid.Empty; }

public enum AccountType
{
    Asset = 0,
    Liability = 1,
    Equity = 2,
    Revenue = 3,
    Expense = 4
}

public enum EntrySide
{
    Debit = 0,
    Credit = 1
}

[Verifiable]
public readonly partial record struct Account
{
    [JsonConstructor]
    public Account(
        AccountId id,
        AccountName name,
        AccountType kind,
        CurrencyCode currency,
        decimal balance,
        bool allowOverdraft)
    {
        Id = id;
        Name = name;
        Kind = kind;
        Currency = currency;
        Balance = balance;
        AllowOverdraft = allowOverdraft;
        VerifiableEntry.Built(this);
    }

    public AccountId Id { get; }
    public AccountName Name { get; }
    public AccountType Kind { get; }
    public CurrencyCode Currency { get; }
    public decimal Balance { get; }
    public bool AllowOverdraft { get; }

    [Invariant("An account balance stays within the ledger's capacity.")]
    public bool BalanceWithinCapacity() => Balance >= -Limits.Balance && Balance <= Limits.Balance;
}

[Verifiable]
public readonly record struct JournalLine(
    AccountId AccountId,
    EntrySide Side,
    PositiveAmount Amount);

[Verifiable]
public readonly partial record struct PostedJournalEntry
{
    [JsonConstructor]
    public PostedJournalEntry(
        JournalEntryId id,
        ImmutableList<JournalLine> lines,
        PositiveDecimal entryDebitTotal,
        PositiveDecimal entryCreditTotal,
        string memo,
        UnixTimestamp postedAt,
        bool isReversed,
        JournalEntryId? reversesEntryId)
    {
        Id = id;
        Lines = lines;
        EntryDebitTotal = entryDebitTotal;
        EntryCreditTotal = entryCreditTotal;
        Memo = memo;
        PostedAt = postedAt;
        IsReversed = isReversed;
        ReversesEntryId = reversesEntryId;
        VerifiableEntry.Built(this);
    }

    public JournalEntryId Id { get; }
    public ImmutableList<JournalLine> Lines { get; }
    public PositiveDecimal EntryDebitTotal { get; }
    public PositiveDecimal EntryCreditTotal { get; }
    public string Memo { get; }
    public UnixTimestamp PostedAt { get; }
    public bool IsReversed { get; }
    public JournalEntryId? ReversesEntryId { get; }

    [Invariant("Every posted journal entry must have equal debits and credits across at least two lines.")]
    public bool IsBalanced() => EntryDebitTotal == EntryCreditTotal && Lines.Count >= 2;
}

[Verifiable]
public readonly partial record struct LedgerState
{
    [JsonConstructor]
    public LedgerState(
        ImmutableDictionary<AccountId, Account> accounts,
        ImmutableList<PostedJournalEntry> journal,
        JournalEntryId nextEntryId,
        NonNegativeDecimal totalDebits,
        NonNegativeDecimal totalCredits)
    {
        Accounts = accounts;
        Journal = journal;
        NextEntryId = nextEntryId;
        TotalDebits = totalDebits;
        TotalCredits = totalCredits;
        VerifiableEntry.Built(this);
    }

    public ImmutableDictionary<AccountId, Account> Accounts { get; }
    public ImmutableList<PostedJournalEntry> Journal { get; }
    public JournalEntryId NextEntryId { get; }
    public NonNegativeDecimal TotalDebits { get; }
    public NonNegativeDecimal TotalCredits { get; }

    [Invariant("Across the entire ledger, total debits must always equal total credits.")]
    public bool IsBalanced() => TotalDebits == TotalCredits;

    [Invariant("Accounts are keyed and compared with the default comparers, so lookups by AccountId mean what the proofs say.")]
    public bool UsesDefaultComparers() =>
        Accounts.KeyComparer == EqualityComparer<AccountId>.Default && Accounts.ValueComparer == EqualityComparer<Account>.Default;

    public static LedgerState CreateEmpty()
    {
        Spec.Ensures<LedgerState>(result =>
            result.TotalDebits == 0m
            && result.TotalCredits == 0m
            && result.NextEntryId == 1
            && result.Accounts.Count == 0
            && result.Journal.Count == 0,
            "An empty ledger starts balanced at zero with no accounts or entries and NextEntryId = 1.");

        return new(
            ImmutableDictionary<AccountId, Account>.Empty,
            ImmutableList<PostedJournalEntry>.Empty,
            JournalEntryId.From(1),
            NonNegativeDecimal.From(0m),
            NonNegativeDecimal.From(0m));
    }
}

[Verifiable]
public readonly record struct LedgerTransition(
    LedgerState State,
    bool IsSuccess,
    string? Error,
    JournalEntryId? CreatedEntryId);

[Verifiable]
public readonly record struct EntryTotals(NonNegativeDecimal DebitTotal, NonNegativeDecimal CreditTotal);

[Verifiable]
public readonly record struct TrialBalanceSummary(
    decimal AssetExpenseTotal,
    decimal LiabilityEquityRevenueTotal,
    int AccountCount);

[Verifiable]
public readonly partial record struct AccountUpdateOutcome
{
    [JsonConstructor]
    public AccountUpdateOutcome(ImmutableDictionary<AccountId, Account> accounts, bool isSuccess, string? error)
    {
        Accounts = accounts;
        IsSuccess = isSuccess;
        Error = error;
        VerifiableEntry.Built(this);
    }

    public ImmutableDictionary<AccountId, Account> Accounts { get; }
    public bool IsSuccess { get; }
    public string? Error { get; }

    [Invariant("Accounts are keyed and compared with the default comparers.")]
    public bool UsesDefaultComparers() =>
        Accounts.KeyComparer == EqualityComparer<AccountId>.Default && Accounts.ValueComparer == EqualityComparer<Account>.Default;
}

[MustConsume]
public readonly record struct PendingLedgerCommit(
    CommandId CommandId,
    string OperationKind,
    LedgerState NextState,
    Account? OpenedAccount,
    PostedJournalEntry? AppendedEntry,
    JournalEntryId? ReversedEntryId,
    UnixTimestamp Timestamp);

[MustConsume]
public readonly record struct UnsentLedgerCommand(
    CommandId CommandId,
    string OperationKind,
    OpenAccountHttpRequest? OpenAccount,
    PostTransferHttpRequest? Transfer,
    PostBalancedEntryHttpRequest? BalancedEntry,
    ReverseEntryHttpRequest? Reverse,
    PostFeeSplitHttpRequest? FeeSplit = null);

[Verifiable]
public readonly record struct LedgerCommitReceipt(
    CommandId CommandId,
    LedgerState State,
    bool WasDuplicate);

[Verifiable]
public readonly record struct LedgerUiState(
    LedgerState State,
    bool IsSyncing,
    CommandId? PendingCommandId,
    string StatusText,
    string? LastError)
{
    public static LedgerUiState Initial() =>
        new(LedgerState.CreateEmpty(), false, null, "Ready", null);
}

public sealed record OpenAccountHttpRequest(
    Guid CommandId,
    int AccountId,
    string? Name,
    AccountType Kind,
    string? Currency,
    bool AllowOverdraft,
    long Timestamp);

public sealed record PostTransferHttpRequest(
    Guid CommandId,
    int FromAccountId,
    int ToAccountId,
    decimal Amount,
    string? Memo,
    long Timestamp);

public sealed record RawJournalLineInput(int AccountId, EntrySide Side, decimal Amount);

public sealed record PostBalancedEntryHttpRequest(
    Guid CommandId,
    List<RawJournalLineInput>? Lines,
    string? Memo,
    long Timestamp);

public sealed record ReverseEntryHttpRequest(
    Guid CommandId,
    int EntryId,
    long Timestamp);

public sealed record PostFeeSplitHttpRequest(
    Guid CommandId,
    int FromAccountId,
    int ToAccountId,
    int FeeAccountId,
    decimal GrossAmount,
    decimal FeeAmount,
    string? Memo,
    long Timestamp);

public sealed record LedgerErrorResponse(string Message, ImmutableArray<ContractViolation> Violations);
