# AccountingApp — Full-Stack Verifiable Double-Entry Ledger

A full-stack double-entry accounting application (`AccountingApp.Shared` + Blazor WebAssembly `AccountingApp.Client` + ASP.NET Core Minimal API `AccountingApp.Server` + SQLite) where Z3 proves `TotalDebits == TotalCredits` across account creation, 2-leg transfers, 3-leg fee splits, arbitrary multi-line journal entries, and reversals.

## The Domain & Rules

[`samples/AccountingApp/AccountingApp.Shared`](AccountingApp.Shared) compiles under `[assembly: Verifiable]`:

- **Constrained value types (`[TypeAlias<T>]` with spirit messages)** in [DomainTypes.cs](AccountingApp.Shared/DomainTypes.cs):
  - `AccountId` (`int`, `value >= 1`) and `JournalEntryId` (`int`, `value >= 1`) — positive nominal identifiers.
  - `AccountName` (`string`, `1..100` chars) and `CurrencyCode` (`string`, length `3`) — validated labels and ISO-style currency codes.
  - `PositiveAmount` (`decimal`, `value > 0m && value <= 1000000000m`), `PositiveDecimal` (`decimal`, `value > 0m && value <= Limits.Total`), and `NonNegativeDecimal` (`decimal`, `value >= 0m && value <= Limits.Total`) — positive transfer/line amounts and non-negative running totals. `Limits.Total` (10^27) keeps every total inside the `decimal` range, so the overflow checks prove.
- **Type `[Invariant]`s:**
  - `Account.BalanceWithinCapacity`: a balance stays within `±Limits.Balance` (10^18).
  - `PostedJournalEntry.IsBalanced`: every posted entry has at least two lines and `TotalDebits == TotalCredits`.
  - `LedgerState.IsBalanced`: across the entire ledger, `TotalDebits == TotalCredits` always holds (*"Across the entire ledger, total debits must always equal total credits."*).
- **Verified operations in [LedgerEngine.cs](AccountingApp.Shared/LedgerEngine.cs):**
  - `OpenAccount` (`[InboundPort]`): initializes an account with zero balance.
  - `PostTransfer` (`[InboundPort]`): debits destination and credits source while enforcing currency match and overdraft rules.
  - `PostFeeSplitTransfer` (`[InboundPort]`): 3-leg split entry — credits source by `grossAmount`, debits destination by `grossAmount - feeAmount`, and debits fee account by `feeAmount`, conserving `TotalDebits == TotalCredits`.
  - `PostCheckedAssetTransfer`: asset-to-asset transfer with explicit balance sufficiency precondition.
  - `PostBalancedEntry` (`[InboundPort]`): multi-line entry validated via `SumEntrySides` and applied via `ApplyLinesToAccounts`, both proved with `Spec.LoopInvariant` + `Spec.Decreases`.
  - `ReverseEntry` (`[InboundPort]`): locates an entry via `FindJournalIndex`, flips debits/credits via `FlipEntryLines`, and marks the original reversed.
  - `ComputeTrialBalance`: sums account asset/liability/equity/revenue/expense balances with `Spec.LoopInvariant` + `Spec.Decreases` into a `TrialBalanceSummary`. Both totals are stated with `Spec.Sum` and proved, as are `SumEntrySides`' debit and credit totals.
- **Linear obligations & I/O boundaries:**
  - `LedgerUiEngine` creates `UnsentLedgerCommand` values; [LedgerCommandDispatcher.cs](AccountingApp.Client/LedgerCommandDispatcher.cs) (`DispatchAsync`) and [SqliteLedgerRepository.cs](AccountingApp.Server/SqliteLedgerRepository.cs) (`CommitAsync`) carry `[ConsumesObligation]` over `PendingLedgerCommit` tokens.
  - [Home.razor](AccountingApp.Client/Pages/Home.razor) exposes 2-leg transfer, 3-leg fee split, and reversal actions plus a "Verify Journal Replay" client audit button.
  - [Program.cs](AccountingApp.Server/Program.cs) and [SqliteLedgerRepository.cs](AccountingApp.Server/SqliteLedgerRepository.cs) wrap HTTP endpoints (`/api/accounts`, `/api/transfers`, `/api/journal/fee-split`, `/api/journal/entry`, `/api/journal/reverse`, `/api/ledger`, `/api/ledger/reset`) in SQLite transactions guarded by an idempotent `command_log`.

## GalaxyCheck Properties & Integration Tests

- **Domain `[Property]` tests** in [AccountingDomainProperties.cs](../../tests/Verifiable.Samples.Tests/AccountingDomainProperties.cs):
  - `DoubleEntryOperations_AlwaysPreserveBalanceAndNonNegativeDebits` — runs randomized sequences of `OpenAccount`, `PostTransfer`, `PostFeeSplitTransfer`, and `ReverseEntry` and checks `LedgerState.IsBalanced` and `ComputeTrialBalance` after every step.
  - `FeeSplitTransfer_DistributesNetAndFeeWithoutRoundingLoss` — checks across generated gross amounts and fee ratios that `to` receives `gross - fee`, `feeAccount` receives `fee`, and total debits/credits grow by `gross`.
  - `CurrencyMismatch_IsRejectedWithoutChangingState` — verifies cross-currency transfers are rejected without mutating accounts or totals.
  - `NonOverdraftAccount_NeverDropsBelowZero` — confirms asset/non-overdraft accounts cannot go negative.
  - `Reversal_RestoresOriginalAccountBalancesAndRejectsDoubleReversal` — proves reversing an entry restores net account balances and blocks duplicate reversal.
  - `InboundPort_RejectsZeroFeeAndShortCurrencyWithSpiritMessages` (`[Fact]`) — verifies `[InboundPort]` boundary rejections report spirit reasons cleanly.
- **Stateful SQLite crash/replay & HTTP tests:**
  - `SqliteLedgerRepository_AndAppendOnlyReplay_MatchVerifiedLedgerState` and `LedgerInboundPort_RejectsNonPositiveAmounts` in [AccountingAppStatefulTests.cs](../../tests/Verifiable.Samples.Tests/AccountingAppStatefulTests.cs) — tests SQLite commit replay and fault injection against the pure model.
  - `AccountingAppServer_EndToEndDoubleEntry_ReplayParity_AndGuards` in [SampleHttpIntegrationTests.cs](../../tests/Verifiable.Samples.Tests/SampleHttpIntegrationTests.cs) — covers accounts, transfers, 3-leg fee splits, reversals, replay parity, and reset over HTTP.

Run the suite:

```powershell
dotnet test tests/Verifiable.Samples.Tests/Verifiable.Samples.Tests.csproj -c Release --filter "FullyQualifiedName~Accounting|FullyQualifiedName~Ledger|FullyQualifiedName~FeeSplit|FullyQualifiedName~DoubleEntry|FullyQualifiedName~Reversal|FullyQualifiedName~Currency|FullyQualifiedName~Overdraft"
```

## Asking `verifiable-query` About `LedgerState`

Check whether **every** method in `AccountingApp.Shared` returning `LedgerState` preserves `TotalDebits == TotalCredits`:

```powershell
dotnet run --project src/Verifiable.Query -c Release -f net10.0 -- check-invariant `
  --project samples/AccountingApp/AccountingApp.Shared/AccountingApp.Shared.csproj `
  --type LedgerState `
  --expr "s => s.TotalDebits == s.TotalCredits"
```

Actual output from Z3:

```text
-- INVARIANT HOLDS (10/10 methods) ------------------------- LedgerState

Claim: s => s.TotalDebits == s.TotalCredits

[HOLDS] LedgerState.CreateEmpty  (1 path)
[HOLDS] LedgerUiState.Initial  (1 path)  -- because: [Invariant] LedgerState.IsBalanced ("Across the entire ledger, total debits must always equal total credits.") [DomainTypes.cs:100]
[HOLDS] LedgerEngine.PostCheckedAssetTransfer  (1 path)  -- because: [Invariant] LedgerState.IsBalanced ("Across the entire ledger, total debits must always equal total credits.") [DomainTypes.cs:100]; how .NET rounds a decimal result [LedgerEngine.cs:39]
[HOLDS] LedgerEngine.OpenAccount  (2 paths)  -- because: [Invariant] LedgerState.IsBalanced ("Across the entire ledger, total debits must always equal total credits.") [DomainTypes.cs:100]
[HOLDS] LedgerEngine.PostTransfer  (9 paths)  -- because: [Invariant] LedgerState.IsBalanced ("Across the entire ledger, total debits must always equal total credits.") [DomainTypes.cs:100]; how .NET rounds a decimal result [LedgerEngine.cs:159]
[HOLDS] LedgerEngine.PostFeeSplitTransfer  (10 paths)  -- because: [Invariant] LedgerState.IsBalanced ("Across the entire ledger, total debits must always equal total credits.") [DomainTypes.cs:100]; how .NET rounds a decimal result [LedgerEngine.cs:272]
[HOLDS] LedgerEngine.PostBalancedEntry  (8 paths)  -- because: [Invariant] LedgerState.IsBalanced ("Across the entire ledger, total debits must always equal total credits.") [DomainTypes.cs:100]; how .NET rounds a decimal result [LedgerEngine.cs:506]; branch condition reaching return (LedgerEngine.cs:535) [LedgerEngine.cs:535]
[HOLDS] LedgerEngine.ReverseEntry  (8 paths)  -- because: [Invariant] LedgerState.IsBalanced ("Across the entire ledger, total debits must always equal total credits.") [DomainTypes.cs:100]; LedgerEngine.FindJournalIndex: Spec.Ensures<int>(result => result >= -1 && result < journal.Count, "Returns either -1 (not found) or a valid index into the journal list.") ("Returns either -1 (not found) or a valid index into the journal list.") [LedgerEngine.cs:540]; [Invariant] PostedJournalEntry.IsBalanced ("Every posted journal entry must have equal debits and credits across at least two lines.") [DomainTypes.cs:88]; branch condition reaching return (LedgerEngine.cs:608) [LedgerEngine.cs:608]; how .NET rounds a decimal result [LedgerEngine.cs:625]; branch condition reaching return (LedgerEngine.cs:658) [LedgerEngine.cs:658]
[HOLDS] LedgerUiEngine.OnCommitConfirmed  (1 path)  -- because: [Invariant] LedgerState.IsBalanced ("Across the entire ledger, total debits must always equal total credits.") [DomainTypes.cs:100]
[HOLDS] LedgerUiEngine.OnCommitFailed  (1 path)  -- because: [Invariant] LedgerState.IsBalanced ("Across the entire ledger, total debits must always equal total credits.") [DomainTypes.cs:100]

All 10 checked methods satisfy the claim.
```

## A True Failure

Suppose someone writes a 3-leg fee split and forgets to subtract `fee` from `net` on the debit side (`var net = gross;` instead of `gross - fee`). Z3 produces an exact fractional decimal counterexample immediately:

```powershell
@'
using Verifiable.Contracts; [assembly: Verifiable] public readonly record struct Ledger(decimal Debits, decimal Credits) { public static Ledger SplitFeeBug(Ledger s, decimal gross, decimal fee) { Spec.Requires(s.Debits >= 0m && s.Debits <= 1_000_000m && s.Debits == s.Credits && gross > 0m && gross <= 1_000_000m && fee > 0m && fee < gross); var net = gross; return new Ledger(s.Debits + net + fee, s.Credits + gross); } }
'@ | dotnet run --project src/Verifiable.Query -c Release -f net10.0 -- ask --stdin --target Ledger.SplitFeeBug --assert "result.Debits == result.Credits" --because "3-leg fee splits must keep debits equal to credits."
```

The bounds on `s.Debits` and `gross` keep the `decimal` sums in range. Overflow is checked by default (also for `decimal`), so without them the query answers `undecided` (exit code `2`), naming the overflow.

Actual counterexample from Z3 (exit code `1`):

```text
-- QUERY REFUTED ----------------------------------------- StdinInput.cs

Z3 found inputs where your claim is false in `Ledger.SplitFeeBug`.

  |
1 | using Verifiable.Contracts; [assembly: Verifiable] public readonly record struct Ledger(decimal Debits, decimal Credits) { public static Ledger SplitFeeBug(Ledger s, decimal gross, decimal fee) { Spec.Requires(s.Debits >= 0m && s.Debits <= 1_000_000m && s.Debits == s.Credits && gross > 0m && gross <= 1_000_000m && fee > 0m && fee < gross); var net = gross; return new Ledger(s.Debits + net + fee, s.Credits + gross); } }
  |                                                                                                                                                                                                                                                                                                                                                                               ^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^

Why this question matters:
    3-leg fee splits must keep debits equal to credits.

Claim:
    result.Debits == result.Credits

Counterexample (reaching StdinInput.cs:1):
    s = Ledger_1(0.5m, 0.5m)
    gross = 999998.5m
    fee = 0.5m
    result = Ledger_1(999999.5m, 999999.0m)

Why the check failed for `result.Debits == result.Credits`:
    Left  (result.Debits):  999999.5m
    Right (result.Credits): 999999.0m
    Expected `999999.5m == 999999.0m`, which is false.

Fix: Strengthen `Spec.Requires(...)` / `--assume`, enforce a `[TypeAlias<T>]`
/ `[Invariant]`, or fix the implementation.
```
