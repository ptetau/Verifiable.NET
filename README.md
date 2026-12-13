# Verifiable.NET

**Write plain C#. State your rules. The build proves they hold for every input.**

Verifiable.NET is a Roslyn analyzer and source generator for C# (.NET 8 to 11). You write contracts as ordinary C# (`Spec.Requires`, `Spec.Ensures`, `[Invariant]`). At build time the [Z3](https://github.com/Z3Prover/z3) solver proves them, or shows you inputs that break them. The contracts are removed from the compiled code, so they cost nothing at run time.

Not on NuGet.org yet. Download the `.nupkg` files from the [latest GitHub release](https://github.com/ptetau/Verifiable.NET/releases) into a folder and add it as a package source:

```bash
dotnet nuget add source ./packages --name verifiable-local
dotnet add package Verifiable.NET
```

Verifiable.NET is a 0.x preview: contracts can change between minor versions, so pin your version. [Readiness](docs/readiness.md) gives the bar for calling it ready, and where it stands.

The package includes Z3 for Windows, Linux and macOS (x64 and Arm64). Nothing else to install. On Linux the bundled Z3 needs glibc 2.38 or newer (Ubuntu 24.04, Debian 13, Fedora 39); on an older distribution, [bring your own Z3](docs/guides/ci.md#bring-your-own-z3).

## A first example

```csharp
using Verifiable.Contracts;

[TypeAlias<decimal>("Amounts are positive, so a transfer never moves zero or negative money.")]
public readonly partial record struct PositiveAmount
{
    public static bool IsValid(decimal value) => value > 0m && value <= 1_000_000_000m;
}

[Verifiable]
public static class Ledger
{
    public static decimal Withdraw(decimal balance, PositiveAmount amount)
    {
        Spec.Requires(balance >= 0m, "Balances are never negative.");
        Spec.Ensures<decimal>(result => result >= 0m, "A withdrawal never overdraws the account.");

        return balance - amount;
    }
}
```

`dotnet build` fails, because the method has a bug. The error shows the line, the reason you gave for the rule, and concrete inputs:

```text
-- PROOF FAILED ---------------------------------------------- Ledger.cs

Z3 found inputs that break a postcondition in `Ledger.Withdraw`.

   |
17 |         return balance - amount;
   |                ^^^^^^^^^^^^^^^^

Why this rule exists:
    A withdrawal never overdraws the account.

Counterexample:
    balance = 0.0
    amount = PositiveAmount_1(0.5m)
    result = -0.5m

Fix: Strengthen Spec.Requires(...) preconditions or correct the return value
to satisfy Spec.Ensures(...).
```

(Shortened. `dotnet build` prints a one-line summary of each error; `verifiable-query check` prints the full message.)

Replace the precondition with the one the method really needs, and the build passes:

```csharp
public static decimal Withdraw(decimal balance, PositiveAmount amount)
{
    Spec.Requires(balance >= amount, "A withdrawal cannot exceed the balance.");
    Spec.Ensures<decimal>(result => result >= 0m, "A withdrawal never overdraws the account.");

    return balance - amount;
}
```

That is now a proof, not a test. It holds for every `balance` and every valid `amount`. Every caller in verified code must in turn prove `balance >= amount` before it calls `Withdraw`.

Continue with [Getting started](docs/getting-started.md).

## Why soundness matters

A verifier is only useful if "proved" can be believed. Verifiable.NET is built around one promise:

> **It never reports a false claim as proved.**

What that means in practice:

- **It refuses what it cannot model.** A language feature or .NET member without an exact model is a build error (`VER101`, `VER006`), never a guess.
- **A proof it cannot finish fails the build.** If the solver gives up, that is `VER103`, not a pass.
- **The usual run-time failures are checked without being asked.** Integer and `decimal` overflow, division by zero, indexes out of range, null dereferences, missing `switch` cases, loops that do not end.
- **Contracts that can never be met are rejected** (`VER105`). They would make every proof after them meaningless.
- **Switching a check off is itself an error** (`VER107`): a `#pragma`, `<NoWarn>`, `[SuppressMessage]` or `.editorconfig` severity that lowers a Verifiable error is reported.
- **A missing solver fails the build** (`VER104`), because nothing was proved.
- **The part that decides "proved" is itself verified.** A small kernel turns solver answers into verdicts, and Verifiable.NET proves that kernel on every build. See [The Trusted Core](docs/trusted-core.md).

The price is that some correct code is refused, and some true claims need help (a tighter precondition, a loop invariant, a lemma). [What is supported, refused and trusted](docs/reference/supported.md) lists exactly where the lines are.

## What it does

| You want to | Use | Guide |
| --- | --- | --- |
| Prove a method's result for every input | `Spec.Requires`, `Spec.Ensures` | [Contracts](docs/guides/contracts.md) |
| Stop `0`, negative numbers or blank strings entering the domain | `[TypeAlias<T>]` | [Domain types](docs/guides/domain-types.md) |
| Keep a rule across several fields | `[Invariant]` | [Domain types](docs/guides/domain-types.md#multi-field-rules-invariant) |
| Prove loops and recursion | `Spec.LoopInvariant`, `Spec.Decreases` | [Loops and recursion](docs/guides/loops-and-recursion.md) |
| Reason about totals | `Spec.Sum`, `[Ghost]` lemmas | [Totals and lemmas](docs/guides/totals-and-lemmas.md) |
| Reject bad HTTP or JSON input at the door | `[InboundPort]` | [Boundaries](docs/guides/inbound-ports.md) |
| Never forget to commit or send | `[MustConsume]` | [Obligations](docs/guides/obligations.md) |
| Keep I/O out of the core, but describe it | `[Effects]` | [Boundaries](docs/guides/inbound-ports.md#effects-for-the-outer-shell-effects) |
| Bring an existing codebase in gradually | `[VerifiableCandidate]` and code fixes | [Scope and adoption](docs/guides/scope-and-adoption.md) |
| Ship a verified library | Contracts travel with the assembly | [Cross-assembly contracts](docs/guides/cross-assembly.md) |
| Handle prices and rules that change on a date | `[ValueTable]`, `[EffectiveFrom]`, `[Migration]` | [Rules that change over time](docs/guides/changing-rules.md) |
| Trace contracts to a signed-off spec | Clause IDs, the contract lock, holes | [Spec traceability](docs/guides/spec-traceability.md) |
| Ask "does this always hold?" without editing code | `verifiable-query ask` | [CLI reference](docs/reference/cli.md) |
| Set up CI, caching and release attestation | | [CI guide](docs/guides/ci.md) |

## What it does not do

- **It does not verify the whole application.** Verified code is a pure core: no I/O, no clocks, no mutable state, no exceptions, no `async`. Controllers, repositories and other shell code stay ordinary C# and are not proved.
- **It does not accept all of C# or .NET.** Mutable classes, `List<T>`, delegates, reflection, and any framework member without a model are refused in verified code. The allowed members are listed in [Framework members](docs/framework-members.md).
- **It does not check that your contracts say what you meant.** It proves the code meets the contract you wrote.
- **It does not prove performance, memory use or thread safety.**
- **It does not always find the proof by itself.** Loops need invariants. Hard arithmetic may need tighter bounds or a helper.

## Install

```bash
dotnet add package Verifiable.NET            # in the project with your domain code
dotnet tool install -g Verifiable.Query      # optional: the verifiable-query command-line tool
```

Until the packages are on NuGet.org, first add the folder holding the release `.nupkg` files as a source: `dotnet nuget add source ./packages --name verifiable-local` (for the tool, add `--add-source ./packages` to `dotnet tool install`).

Then put `[Verifiable]` on a class (or `[assembly: Verifiable]` in one file) and run `dotnet build`.

| Package | Contents |
| --- | --- |
| `Verifiable.NET` | The usual single reference: contracts, analyzers, generators, code fixes and Z3. |
| `Verifiable.Query` | The `verifiable-query` tool: `ask`, `check`, `explain`, `fix`, `attest` and more. |
| `Verifiable.Z3` | Z3 for six platforms. Included in `Verifiable.NET`. |
| `Verifiable.Contracts`, `Verifiable.Analyzers`, `Verifiable.Generators`, `Verifiable.CodeFixes` | The parts of `Verifiable.NET`, for builds that [bring their own Z3](docs/guides/ci.md#bring-your-own-z3). |
| `Verifiable.Testing` | Test helpers, including model-versus-database tests. |

No package is on NuGet.org yet. Every package is attached to each GitHub release.

## Documentation

| | |
| --- | --- |
| [Getting started](docs/getting-started.md) | Install, first proof, first failure and fix. |
| [Guides](docs/README.md#guides) | Contracts, domain types, loops, numbers, collections, strings, dates, boundaries and more. |
| [Diagnostics](docs/reference/diagnostics.md) | Every `VER` ID: meaning and usual fix. |
| [Troubleshooting](docs/troubleshooting.md) | A proof fails, the solver gives up, code is refused. |
| [Supported, refused, trusted](docs/reference/supported.md) | Where the lines are. |
| [CLI reference](docs/reference/cli.md) | Every `verifiable-query` command. |
| [Build settings](docs/reference/msbuild.md) | MSBuild properties and environment variables. |
| [The Trusted Core](docs/trusted-core.md) | What decides "proved", and what is still trusted. |
| [Agent guide](docs/agents.md), [`llms.txt`](llms.txt) | For AI agents and pipelines. |

## Samples

| Sample | Shows |
| --- | --- |
| [TodoApp](samples/TodoApp/README.md) | Blazor + ASP.NET Core + SQLite. Constrained types, `[InboundPort]` validation, loops, `[MustConsume]`, idempotent persistence. |
| [AccountingApp](samples/AccountingApp/README.md) | A double-entry ledger where debits equal credits is proved across multi-line entries, transfers and reversals. |
| [InventoryPricing](samples/InventoryPricing/README.md) | A pure library: overflow proofs, bounds, and `Result<T, TError>` pricing loops. |

[`samples/README.md`](samples/README.md) has a pattern matrix and commands to run.

## For AI agents

- Set `VERIFIABLE_AGENT=1`. Proof failures then carry a one-line JSON counterexample.
- Every `verifiable-query` command has the same exit codes and a versioned JSON schema (`--format json`).
- `verifiable-query mcp` serves the commands as MCP tools.
- Every `Verifiable.*` package carries `llms.txt` at its root.

See the [agent guide](docs/agents.md).

## Building this repository

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and Z3. The build proves the kernel in `src/Verifiable.Core`, so it stops with `VER104` if Z3 is missing.

```bash
bash scripts/install-z3.sh        # Linux / macOS   (Windows: powershell -ExecutionPolicy Bypass -File scripts/install-z3.ps1)
./scripts/verify.sh               # build and run all tests   (Windows: .\scripts\verify.ps1)
```

Tests use [GalaxyCheck](https://github.com/ptetau/GalaxyCheck) (in `external/GalaxyCheck`) for property-based testing. CI also installs the .NET 8, 9 and 11 SDKs to test every target. Contributor notes are in [`AGENTS.md`](AGENTS.md).
