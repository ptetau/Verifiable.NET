# Verifiable.NET

**Write plain C#. Explain why your rules exist. Let the compiler prove they hold before the code ever runs.**

Verifiable.NET adds compile-time verification and boundary validation to ordinary C# projects (.NET 8 to .NET 11). You don't learn a new proof language, and the contracts cost nothing at run time: they are standard C# attributes and `Spec.*` calls, checked at build time by Roslyn and [Z3](https://github.com/Z3Prover/z3), and removed from the compiled code.

```bash
dotnet add package Verifiable.NET
```

The package includes Z3 for Windows, Linux and macOS (x64 and Arm64). See [Quick Start](#quick-start).

---

## What problem are you trying to solve?

### 1. "Stop `0`, negative numbers, or blank strings from sneaking into my domain"

In normal C#, a `TodoId`, `AccountId`, or `PositiveAmount` is just an `int` or `decimal`, so anyone can accidentally pass `0`, `-5`, or swap two IDs.

With `[TypeAlias<T>]`, you define a tiny immutable struct, write one `IsValid` rule, and explain *why* in plain English:

```csharp
using Verifiable.Contracts;

[assembly: Verifiable]

[TypeAlias<decimal>("Order amounts must be strictly positive so transfers never move zero or negative money.")]
public readonly partial record struct PositiveAmount
{
    public static bool IsValid(decimal value) => value > 0m && value <= 1_000_000_000m;
}
```

Verifiable.NET generates `.From(...)`, `.TryFrom(...)`, `.TryMarshal(...)`, ordering operators, and a validating `System.Text.Json` converter.

---

### 2. "Prove a business rule holds for every possible input—not just 3 unit tests"

Even good unit tests only check a handful of examples. Inside a `[Verifiable]` class or assembly, `Spec.Requires`, `Spec.Ensures`, and `[Invariant]` let the compiler check **all** valid execution paths using Z3:

```csharp
[Verifiable]
public static class LedgerEngine
{
    public static decimal Withdraw(decimal balance, PositiveAmount amount)
    {
        Spec.Requires(
            balance >= amount,
            "A withdrawal cannot exceed the account balance.");
        Spec.Ensures<decimal>(
            result => result >= 0m,
            "Balances must stay non-negative after every withdrawal.");

        return balance - amount;
    }
}
```

If you write a bug—say you forget the `Spec.Requires` check above—the build fails with an **Elm-style error** that shows the exact line, reminds you *why* the rule exists, and gives concrete inputs that break it:

```text
LedgerEngine.cs(23,16): error VER102: Postcondition of LedgerEngine.Withdraw fails: Balances must stay non-negative after every withdrawal.; balance = 0.0, amount = PositiveAmount_1(1.0), result = -1.0
-- PROOF FAILED --------------------------------------------- LedgerEngine.cs

Z3 found inputs that break a postcondition in `LedgerEngine.Withdraw`.

   |
23 |         return balance - amount;
   |                ^^^^^^^^^^^^^^^^

The postcondition that failed is declared here (LedgerEngine.cs:19):

   |
19|>         Spec.Ensures<decimal>(
20|>             result => result >= 0m,
21|>             "Balances must stay non-negative after every withdrawal.");

Why this rule exists:
    Balances must stay non-negative after every withdrawal.

Contract:
    Postcondition: Spec.Ensures<decimal>(
            result => result >= 0m,
            "Balances must stay non-negative after every withdrawal.")

Counterexample:
    balance = 0.0
    amount = PositiveAmount_1(1.0)
    result = -1.0

Why the check failed for `result >= 0m`:
    Left  (result):  -1.0
    Right (0m): 0.0
    Expected `-1.0 >= 0.0`, which is false.

Fix: Strengthen Spec.Requires(...) preconditions or correct the return value
to satisfy Spec.Ensures(...). Off-by-one boundary: `-1.0` misses `0.0` by
exactly 1. Check for an off-by-one condition or missing bound.
```

Without the precondition the build also reports a second `VER102`: `balance - amount` can overflow `decimal` when `balance` is near `decimal.MinValue`. Overflow is checked by default (see [What the build checks by default](#what-the-build-checks-by-default)).

`dotnet build` may show only the first line. To capture the full diagnostic and counterexample JSON, see the [agent guide](docs/agents.md#structured-counterexample-json-ver102--elm-output).

For contracts that use `??`, call helpers, or project a DTO into a record, see [Writing contracts with helpers](docs/manual.md#writing-contracts-with-helpers). If your build agent already has Z3, see [Bring your own Z3](docs/manual.md#bring-your-own-z3).

---

### 3. "Reject bad HTTP / JSON payloads cleanly at the door"

Validation belongs at the edge of your app so your core domain never sees half-baked objects. Put `[InboundPort]` on any entry method:

```csharp
[InboundPort]
public static TodoTransition Add(TodoBoard board, TodoTitle title, UnixTimestamp now)
```

Verifiable.NET generates a matching wire DTO and `TryMarshal(...)` gate (`TodoEnginePort.Add(...)`) that:

1. Checks every `[TypeAlias<T>]` rule (using your plain-English description on failure),
2. Checks every `[Invariant("...")]` on input records,
3. Checks every leading `Spec.Requires(..., "...")`, and
4. Returns `MarshalResult<T>` with clean `ContractViolation` messages ready for a `400 BadRequest` response.

---

### 4. "Stop forgetting to save changes or send queued commands"

When an action creates work that **must** be finished—like submitting an API request or committing a database transaction—mark the token struct `[MustConsume]`:

```csharp
[MustConsume]
public readonly record struct PendingTodoCommit(/* ... */);

[ConsumesObligation]
public static void Commit(PendingTodoCommit pending) { /* write to SQLite */ }
```

If any branch returns early, drops the return value, overwrites it, or discards it (`_ = ...`), the compiler stops with `VER007 -- UNCONSUMED OBLIGATION` until every path consumes, returns, or calls `Obligation.Discard(...)`.

---

### 5. "Keep verified code honest (no hidden `DateTime.UtcNow`, mutable lists, or throws)"

Inside `[Verifiable]`, the compiler enforces determinism (`VER001`–`VER006`) so proofs mean what they say and bugs are trivial to reproduce:

- Pass clocks and IDs explicitly (`UnixTimestamp now`, `CommandId commandId`) instead of reading `DateTime.UtcNow` or `Guid.NewGuid()`.
- Use `readonly record struct`, `ImmutableList<T>`, and `ImmutableDictionary<K, V>` instead of mutable classes or `List<T>`.
- Return explicit `Result<T, TError>` or transition values instead of throwing exceptions for domain errors.

Need an escape hatch for an I/O controller, logging, or SQLite adapter? Leave `[Verifiable]` off the outer shell—or put `[assembly: Verifiable]` on your shared domain project and opt individual boundary helpers out with `[Unverifiable]`.

---

### 6. "Adopt this slowly on an existing C# codebase without breaking the build"

You do not have to rewrite everything at once:

1. Add `[VerifiableCandidate]` to a class, method, or assembly. Violations appear as **warnings**, not build errors.
2. Apply the available `Verifiable.CodeFixes` for `VER001`–`VER006`. For `VER004`, the fix can move an eager clock or GUID read into a private method parameter when all callers can be updated in the same document. If a loop creates one GUID per item, keep that allocation per item; passing one GUID for the whole batch changes the result.
3. Flip `[VerifiableCandidate]` to `[Verifiable]` when the warnings reach zero.

---

### 7. "Ask whether a business rule holds (e.g., credits == debits)—and see *why* or *why not*"

Sometimes you want to ask an interactive question about your domain—without editing source files to add a new contract first. `Verifiable.Query` (`verifiable-query`) is a pure **.NET Core** CLI tool built on the same Roslyn + Z3 prover:

```powershell
# Ask across every method producing LedgerState whether debits always equal credits
dotnet run --project src/Verifiable.Query -c Release -- check-invariant `
  --project samples/AccountingApp/AccountingApp.Shared/AccountingApp.Shared.csproj `
  --type LedgerState `
  --expr "s => s.TotalDebits == s.TotalCredits"

# Ask why a specific transfer preserves balance
dotnet run --project src/Verifiable.Query -c Release -- ask `
  --project samples/AccountingApp/AccountingApp.Shared/AccountingApp.Shared.csproj `
  --target LedgerEngine.PostTransfer `
  --assert "result.State.TotalDebits == result.State.TotalCredits"
```

- **If it holds:** Z3 returns the minimal proof core (`-- QUERY HOLDS`), listing the exact `[Invariant]`, `[TypeAlias<T>]`, and `Spec.*` rules responsible—along with their `file:line` and plain-English spirit strings.
- **If it fails:** Z3 returns `-- QUERY REFUTED` with a concrete counterexample (`from = ...`, `amount = ...`, `result = ...`) and the exact `return` line where it happens.
- **Agent-friendly:** Add `--format json` or set `VERIFIABLE_AGENT=1` for single-line `<verifiable-query-result>{...}</verifiable-query-result>` output and exit codes that mean the same on every command (`0` proved, `1` refuted, `2` undecided, `3` input error, `4` tool missing). JSON follows the published schemas in `docs/schemas`.

---

### 8. "Show which spec sentence each contract came from"

Tag contracts and constrained types with a clause ID (`Spec.Requires(..., clause: "C1")`, `[TypeAlias<decimal>("...", Clause = "C1")]`, `[Clause("L1")]` on a record), list the clauses in `verifiable.clauses.json`, and the build fails on a clause with no code (`VER402`) or an unknown ID (`VER401`), and warns on code with no clause (`VER403`). Mark a contract that exists only for the proof (an overflow guard, say) with `clause: Spec.Technical` to leave it out of that warning. `verifiable-query clauses <project>` prints the clause-to-code map as JSON. See [the manual](docs/manual.md#12-clause-ids-and-coverage-clause-verifiableclausesjson).

**One-answer check.** A weak contract lets the code pick any answer and the proof still passes. `verifiable-query one-answer <project>` asks Z3 whether two different results can both meet each contract and reports `fixed`, `open` (with the input and the two results) or `inconclusive`. Mark methods where several answers are fine with `[AnyValidResult("why")]`; build with `-p:VerifiableRequireOneAnswer=true` to make an unmarked open method an error (`VER410`). See [the manual](docs/manual.md#14-one-answer-check-anyvalidresult-verifiablerequireoneanswer).

---

### 9. "Mark a body the LLM still has to write"

`return Spec.Hole<T>("C3");` (or the statement `Spec.Hole("C3");` in a `void` method) compiles but always fails the build with `VER408`, so an unwritten body never passes as proved. With `VERIFIABLE_AGENT=1` the build lists each hole with its signature, contracts and clause text, and `verifiable-query holes <project>` prints the same work list as JSON. See [the manual](docs/manual.md#holes-bodies-not-written-yet).

---

### 10. "Let an agent or a spec pipeline fill in the code"

`verifiable-query` has commands built for agents and for tools that turn a signed-off spec into code: `pack` (everything needed to work on one method), `check --target` (prove just that method, with cached answers), `fix` (code fixes as text edits), `explain` (what a rule means, with a worked example), `export` and `impact` (contracts as JSON, and what a contract change breaks), `lock` (stop a body author from changing a signed-off contract), `data` (check existing rows against the current rules), `mcp` (every command as an MCP tool) and `tools install` (the pinned Z3). Every command has the same exit codes and a versioned JSON schema. Dated value tables (`[ValueTable]`, `[EffectiveFrom]`), proved migrations (`[Migration]`) and closed effect unions (`[Effects]`) keep rules that change over time verifiable. See the [command reference](docs/manual.md#command-reference) and the [agent guide](docs/agents.md).

---

## What the build checks by default

`[Verifiable]` code is sound by default. If you are upgrading from v0.4, these now fail the build:

- **Overflow.** `int`, `uint`, `long`, `ulong` and `decimal` arithmetic must not overflow; a possible overflow is `VER102`. Bound the inputs with `Spec.Requires`, or let integer arithmetic wrap with `unchecked(...)` or `[UncheckedArithmetic]` (`decimal` is always checked).
- **A missing Z3** is `VER104`. Opt out with `<VerifiableAllowMissingZ3>true</VerifiableAllowMissingZ3>`.
- **Weakening any Verifiable error** with a `#pragma`, `[SuppressMessage]`, `.editorconfig` severity or `<NoWarn>` is `VER107`. Opt out with `<VerifiableAllowWeakenedProofs>true</VerifiableAllowWeakenedProofs>`.
- **Contracts that can never be met** are `VER105`, also for methods with only `Spec.Requires`, `Spec.Hole` bodies, and types whose own rules admit no value.
- **Loops and recursion without a termination measure** (`Spec.Decreases`) are `VER101`.
- **Hand-written files that look generated** (`*.g.cs`, `// <auto-generated/>`) are analysed. Only the Verifiable generators' own output is exempt.
- **Calls into another assembly** that need a precondition, type rule or property value that assembly could not export are refused (`VER006`); the library build gets `VER211`.

And these behave differently:

- `[assembly: Verifiable]` no longer covers types marked `[GeneratedCode]`. Put `[Verifiable]` on such a type to verify it.
- `with` on a record class is modelled only when the record is sealed, has no hand-written copy constructor (its own or a base record's), and the receiver is not nullable; otherwise it is `VER101`.
- An `[EffectiveFrom]` dispatcher requires a date on or after the first version.
- A `[Migration]` may not have `Spec.Requires` (`VER112`); a field read only in contracts does not count as read (`VER113`). An `[Effects]` method with a default body is `VER208`.
- The contract lock is format 3. Rewrite an old `verifiable.lock.json` with `verifiable-query lock <project>`.
- `verifiable-query` exit codes are the same on every command: `0` proved, `1` refuted, `2` undecided, `3` input error, `4` tool missing.

The [manual](docs/manual.md#what-the-build-checks-by-default) explains each one.

---

## Quick Start

### Use it in your project

```bash
dotnet add package Verifiable.NET
```

The package works in projects that target .NET 8, 9, 10 or 11. It includes `Verifiable.Z3`, which ships Z3 for `win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, `osx-x64` and `osx-arm64`, so nothing else needs installing. If your build agents already have Z3, see [Bring your own Z3](docs/manual.md#bring-your-own-z3).

Put `[assembly: Verifiable]` in one file (or `[Verifiable]` on the types you want proved) and run `dotnet build`.

Install the `verifiable-query` command-line tool from NuGet.org:

```bash
dotnet tool install -g Verifiable.Query
```

In a checkout of this repository you can also run it with `dotnet run --project src/Verifiable.Query -c Release -- <command>`.

### Build this repository

- [.NET 10 SDK](https://dotnet.microsoft.com/download) (CI also installs the .NET 8, 9 and 11 SDKs to test every target).
- [Z3 SMT Solver](https://github.com/Z3Prover/z3) (auto-discovered from `VERIFIABLE_Z3_PATH`, `.tools/z3/`, `~/.verifiable/z3/`, or `PATH`). Building this repository needs it: the build proves the kernel in `src/Verifiable.Core` and stops with `VER104` if Z3 is missing.

Install Z3 in one command:

```powershell
# Windows
powershell -ExecutionPolicy Bypass -File scripts/install-z3.ps1
```

```bash
# Linux / macOS
bash scripts/install-z3.sh
```

### Build & Run All Tests

```powershell
# Windows
.\scripts\verify.ps1
```

```bash
# Linux / macOS
./scripts/verify.sh
```

Verifiable.NET uses **GalaxyCheck** (`external/GalaxyCheck`, via `GalaxyCheck.Xunit`) for property-based and stateful testing across generators, Z3 counterexample soundness, and SQLite crash/replay tests.

---

## Package Architecture

`Verifiable.NET`, `Verifiable.Z3` and the `Verifiable.Query` tool are on NuGet.org. Every package, including the components below, is attached to each GitHub release.

| Package | What it ships |
| --- | --- |
| `Verifiable.NET` | Everything below except `Verifiable.Testing` and `Verifiable.Query`: the contracts library, generators, analyzers and code fixes, plus `Verifiable.Z3`. |
| `Verifiable.Z3` | Z3 binaries for six platforms, and the `VerifiableZ3Path` property that points the analyzers at them. |
| `Verifiable.Contracts` | Zero-dependency attributes (`[Verifiable]`, `[TypeAlias<T>]`, `[Refined<T>]`, `[Invariant]`, `[InboundPort]`, `[MapTo]`, `[MustConsume]`, `[Clause]`, `[AnyValidResult]`, `[ValueTable]`, `[EffectiveFrom]`, `[Migration]`, `[Effects]`, ...), `Spec.*` contracts (removed from the compiled code), `Result<T, TError>`, and `MarshalResult<T>`. |
| `Verifiable.Generators` | Source generators for `[TypeAlias<T>]` / `[Refined<T>]` structs and their JSON converters, `[InboundPort]` validation wrappers, `[MapTo]` projections, dated value tables and rule dispatchers, effect unions, and cross-assembly contract metadata (`VER201`–`VER208`, `VER211`, `VER212`). |
| `Verifiable.Analyzers` | Gatekeeper (`VER001`–`VER006`), linear obligation checker (`VER007`), Z3 proof engine (`VER101`–`VER106`), suppression audit (`VER107`), migrations (`VER112`–`VER114`), closed effect unions (`VER209`), clause, lock, hole and one-answer checks (`VER401`–`VER411`), with Elm-style diagnostics. |
| `Verifiable.CodeFixes` | Automated IDE/Roslyn refactorings for `[VerifiableCandidate]` migration. |
| `Verifiable.Testing` | GalaxyCheck generators, `DomainModel` model-versus-database tests, and fault-injected persistence test helpers. |
| `Verifiable.Query` | The `verifiable-query` .NET tool: `ask` and `check-invariant` queries with Z3 unsat-core explanations, `check` and `build`, and the agent and pipeline commands (`pack`, `fix`, `explain`, `export`, `impact`, `lock`, `clauses`, `holes`, `one-answer`, `data`, `mcp`, `tools`, ...). See the [command reference](docs/manual.md#command-reference). |

Inside these packages, the code that decides whether a proof passes is kept in one small, separate kernel (`src/Verifiable.Core`) that Verifiable.NET proves with its own Z3 checks on every build. See [The Trusted Core](docs/trusted-core.md) for what is proved and what is still trusted.

---

## Working Sample Applications

See [**`samples/README.md`**](samples/README.md) for a cross-sample pattern matrix, runnable `verifiable-query` commands, and bug counterexamples.

| Sample | Core Library | Client & Server | What It Demonstrates |
| --- | --- | --- | --- |
| [**TodoApp**](samples/TodoApp/README.md) | [`samples/TodoApp/TodoApp.Shared`](samples/TodoApp/TodoApp.Shared) | Blazor Wasm + ASP.NET Core + SQLite | `[assembly: Verifiable]`, constrained types with spirit messages, MVU state transitions, `[InboundPort]` validation (`Add`/`Complete`/`Delete`/`Rename`/`Reopen`), `Spec.LoopInvariant` + `Spec.Decreases`, `[MustConsume]` obligations, idempotent SQLite persistence. |
| [**AccountingApp**](samples/AccountingApp/README.md) | [`samples/AccountingApp/AccountingApp.Shared`](samples/AccountingApp/AccountingApp.Shared) | Blazor Wasm + ASP.NET Core + SQLite | Double-entry ledger where `TotalDebits == TotalCredits` is proved by Z3 across multi-line entries (`Spec.LoopInvariant` / `Spec.Decreases`), 2-leg and 3-leg fee-split transfers, trial balance computation, and reversals. |
| [**InventoryPricing**](samples/InventoryPricing/README.md) | [`samples/InventoryPricing`](samples/InventoryPricing) | Pure domain library | overflow/underflow proofs (checked by default, `[CheckedArithmetic]` for 32-bit BitVec), `WarehouseBin.ReadUnchecked` fixed-buffer bounds, `BasisPoints` share bounds, and `Result<T, PricingError>` cart pricing loops. |

---

## Agent & AI Integration (`VERIFIABLE_AGENT=1`)

Verifiable.NET works cleanly in automated coding loops:

- Set `VERIFIABLE_AGENT=1` so `VER102` diagnostics include a single-line `<verifiable-counterexample>{...}</verifiable-counterexample>` JSON payload (with `"rule"`, `"symbol"`, `"kind"`, `"contract"`, `"reason"`, `"counterexample"`, `"smtHash"`, and `"fix"`).
- Set `GALAXYCHECK_AGENT=1` for deterministic seed `0`, concise failure output, and `<galaxycheck-failure>` JSON.
- `verifiable-query` gives every command the same exit codes and a versioned JSON schema (`--format json`); `verifiable-query mcp` serves the commands as MCP tools.
- Every `Verifiable.*` NuGet package bundles `llms.txt` at the package root.

---

## Further Reading

- **[User Manual & Cookbook](docs/manual.md)** — Problem-by-problem recipes, scoping rules, loop proofs, the full diagnostic index and the `verifiable-query` command reference.
- **[Agent Guide](AGENTS.md)** & **[Machine Schema Reference](docs/agents.md)** — Exact JSON schemas and automation workflows.
- **[Compact Reference (`llms.txt`)](llms.txt)** — Single-file quick reference for LLMs.
- **[The Trusted Core](docs/trusted-core.md)** — What decides "proved", how it is checked, and what is still trusted.
- **[Framework members](docs/framework-members.md)** — Every .NET member that `[Verifiable]` code may call, what it can throw and what the analyzer then asks you to prove. Anything not listed is refused (`VER006`).
