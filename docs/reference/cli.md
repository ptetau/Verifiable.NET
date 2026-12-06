# `verifiable-query` command reference

`verifiable-query` is a .NET command-line tool. It needs only .NET and Z3. It asks questions about your contracts, runs the same checks as the build, and produces reports for pipelines.

```bash
dotnet tool install -g Verifiable.Query
verifiable-query tools install          # only if Z3 is not installed yet
```

`verifiable-query --help` prints the usage. `verifiable-query --version` prints the version. `verifiable-query describe --format json` lists every command with its options and schema.

- [Asking a question: `ask`](#ask)
- [Common options](#common-options)
- [Exit codes](#exit-codes)
- [JSON output](#json-output)
- [All commands](#all-commands)
- [Command details](#command-details)

## Ask

`ask` proves or refutes a claim about a method's result, without touching your source. In the claim, `result` is the return value and the parameters keep their names.

Given this file:

```csharp
[Verifiable]
public static class Account
{
    public static int Withdraw(int balance, int amount)
    {
        Spec.Requires(amount >= 0 && amount <= balance, "You cannot withdraw more than the balance.");
        Spec.Requires(balance <= 1_000_000, "Balances are bounded.");
        Spec.Ensures<int>(r => r >= 0, "The balance never goes negative.");
        return balance - amount;
    }
}
```

A claim that holds:

```bash
verifiable-query ask --file Account.cs --target Account.Withdraw --assert "result <= balance"
```

```text
-- QUERY HOLDS ------------------------------------------------- Account.cs

Proved for all reachable execution paths (1 checked) in `Account.Withdraw`.

Claim:
    result <= balance

Why it holds (from Z3 proof core):
    1. [Requires] Spec.Requires(amount >= 0 && amount <= balance, "You cannot withdraw more than the balance.")  (Account.cs:8)
       Spirit: "You cannot withdraw more than the balance."
```

A claim that does not:

```bash
verifiable-query ask --file Account.cs --target Account.Withdraw --assert "result < balance"
```

```text
-- QUERY REFUTED ----------------------------------------------- Account.cs

Z3 found inputs where your claim is false in `Account.Withdraw`.

Claim:
    result < balance

Counterexample (reaching Account.cs:11):
    balance = 0
    amount = 0
    result = 0
```

Add a hypothesis with `--assume`:

```bash
verifiable-query ask --file Account.cs --target Account.Withdraw --assume "amount > 0" --assert "result < balance"
```

(The outputs above are shortened: the code excerpts and the `Fix:` line are left out.)

What to know:

- **The answer lists the rules it used.** A proved claim shows which `Spec.Requires`, `[Invariant]` and `[TypeAlias<T>]` rules the proof needed, with their `because` text.
- **A vacuous proof is flagged.** If the premises can never hold, the claim is "proved" only because no input reaches it, and the result says so (`vacuous`).
- **Safety comes first.** Before it checks the claim, `ask` proves the safety obligations on the way: overflow, division by zero, collection bounds, callee preconditions.
  - If Z3 finds inputs that break one, the answer is `refuted` (exit `1`). The method fails before it returns for those inputs. The message names the obligation and gives the inputs.
  - If Z3 cannot decide one, the answer is `undecided` (exit `2`).
  - Either way, bound the inputs with `Spec.Requires` or `--assume` and ask again.
- **A claim that does not bind** (a misspelt name) is an input error (exit `3`). The message lists the names in scope.
- **A method with a `Spec.Hole`** cannot be asked about (exit `3`).

To check a claim on every method that returns a type, use `check-invariant`:

```bash
verifiable-query check-invariant --project Ledger.csproj --type LedgerState --expr "s => s.TotalDebits == s.TotalCredits"
```

## Common options

| Option | Meaning |
| --- | --- |
| `--project <path>` | A `.csproj` file or a folder of C# sources. |
| `--file <path>` | A standalone `.cs` file. May be repeated. |
| `--stdin` | Read C# source from standard input. |
| `--format json\|elm` | Output format. `elm` (the default) is for people; `json` is for tools. |
| `--z3 <path>` | An explicit Z3 executable. |
| `--timeout <ms>` | Wall-clock limit per proof obligation. |
| `--limit <n>`, `--cursor <c>` | Paging of JSON lists (default 50 items, at most 1000). |
| `--color auto\|always\|never` | Colour for people. `NO_COLOR` is honoured. Never coloured under `VERIFIABLE_AGENT=1`. |

`build`, `clauses`, `holes`, `lock`, `one-answer`, `export` and `attest` also take the project as their first argument: `verifiable-query holes MyApp.csproj`.

The tool is never interactive. It does not prompt, and it reads standard input only with `--stdin`.

## Exit codes

Every command uses the same codes. The JSON `status` carries the same word.

| Exit | `status` | Meaning |
| --- | --- | --- |
| `0` | `proved` | The claim was proved on every reachable path, or the check or report found nothing wrong. |
| `1` | `refuted` | A counterexample was found; or `check` / `build` found proof or rule errors; or a report found what it looks for (an uncovered clause, a hole, a changed lock entry, an open contract, a failing row, a broken proof). |
| `2` | `undecided` | The solver ran out of budget or answered `unknown` (`VER103`, `VER106`), or a safety obligation of `ask` could not be decided, and nothing was refuted. |
| `3` | `input_error` | Bad arguments, a missing file, code that does not compile (`CS*`), a malformed clause manifest (`VER404`), or a query expression that does not bind. |
| `4` | `tool_missing` | Z3 was not found (`VER104`). Run `verifiable-query tools install z3`, set `VERIFIABLE_Z3_PATH`, or pass `--z3 <path>`. |

## JSON output

`--format json` writes one JSON document to standard output.

- Its first property is `schema`, for example `"verifiable-query/check@1"`.
- Each command's schema is published in [`docs/schemas`](../schemas/). The schemas are closed (no extra properties) and fix the property order.
- The version after `@` changes only on a breaking change.
- The same input gives byte-identical output. Paths are relative with `/`. There are no timestamps and no random ordering. (`check --stats` and `--profile` add timing data and are the exception.)
- JSON never contains colour codes.
- A field that cannot be filled is `null`, never missing.

The field lists for diagnostics and query results, the paging rules and the agent tags are in the [agent guide](../agents.md#the-output-contract).

## All commands

| Command | What it does | Exit codes | Schema |
| --- | --- | --- | --- |
| [`ask`](#ask) | Prove or refute a claim about a method's result. | 0–4 | `query@1` |
| [`check-invariant`](#check-invariant) | Check a claim on every `[Verifiable]` method that returns a given type. | 0–4 | `query@1` |
| [`check`](#check) | Compile, run every analyzer and prove with Z3, in process. | 0–4 | `check@1` |
| [`build`](#build) | Run `dotnet build` and present its diagnostics. | 0–4 | `check@1` |
| [`list`](#list) | List queryable methods, invariants and constrained types. | 0, 3 | `list@1` |
| [`explain`](#explain) | Explain a rule, with a worked example. | 0, 3 | `explain@1` |
| [`fix`](#fix) | Run the code fixes and return them as text edits. | 0, 3 | `fix@1` |
| [`clauses`](#clauses) | Map clause IDs to the code that carries them. | 0, 1, 3 | `clauses@1` |
| [`holes`](#holes) | List every `Spec.Hole`. | 0, 1, 3 | `holes@1` |
| [`lock`](#lock) | Write or check the contract lock. | 0, 1, 3 | `lock@1` |
| [`one-answer`](#one-answer) | Report whether each contract fixes one result. | 0, 1, 3 | `one-answer@1` |
| [`attest`](#attest) | Verify with every check forced on, and write an attestation. | 0–4 | `attest@1` |
| [`export`](#export) | Print every contract as JSON expression trees. | 0, 3 | `export@1` |
| [`impact`](#impact) | Compare two exports and list the proofs a change breaks. | 0, 1, 3 | `impact@1` |
| [`data`](#data) | Check stored rows against the current rules. | 0, 1, 3 | `data@1` |
| [`pack`](#pack) | Everything an agent needs to work on one method. | 0, 3 | `pack@1` |
| [`describe`](#describe) | List every command, its options and its schema. | 0 | `describe@1` |
| [`tools`](#tools) | Show or install the pinned Z3. | 0, 3, 4 | `tools@1` |
| [`mcp`](#mcp) | Serve the commands as Model Context Protocol tools. | | JSON-RPC |

## Command details

### check-invariant

```bash
verifiable-query check-invariant --project App.csproj --type LedgerState --expr "s => s.TotalDebits == s.TotalCredits"
```

| Option | Meaning |
| --- | --- |
| `--type <name>` | The domain type. |
| `--expr <lambda>` (alias `--assert`) | The claim about a value of the type. |
| `--assume <expr>` | An extra assumption. |
| `--because <text>` | Why the question is asked. |
| `--timeout <ms>`, `--z3 <path>` | As above. |

### Options of `ask`

| Option | Meaning |
| --- | --- |
| `--target <symbols>` (alias `--symbol`) | `Type.Method`, or `Type` for all its methods. Comma-separated. |
| `--all` | Ask about every `[Verifiable]` method. |
| `--assert <expr>` (alias `--expr`) | The boolean claim. |
| `--assume <expr>` | An extra assumption. |
| `--because <text>` | Why the question is asked. |
| `--timeout <ms>` | Wall-clock limit per obligation (default 5000). |
| `--verbose` | Include internal trace steps. |

### check

Runs the gatekeeper and the prover in process and prints each diagnostic in full. It gives the same verdicts as `dotnet build`, without MSBuild's one-line messages.

```bash
verifiable-query check --project App.csproj
verifiable-query check --project App.csproj --target LedgerEngine.PostTransfer --format json
verifiable-query check --project App.csproj --clause C3
verifiable-query check --sarif build.sarif
```

| Option | Meaning |
| --- | --- |
| `--target <symbols>` (alias `--symbol`) | `Type` or `Type.Member` names, comma-separated, simple or namespace-qualified. Only those methods are sent to Z3, and only diagnostics about them are reported. A name that matches nothing is an input error (exit `3`) with suggestions. |
| `--clause <ids>` | Only the symbols that carry these clause IDs. |
| `--sarif <file>` | Present a SARIF 2.1 log written by `dotnet build -p:ErrorLog=build.sarif%2Cversion=2.1`, instead of checking. |
| `--timeout <ms>` | A wall-clock limit per obligation. Without it, the default work limit applies. See [Solver budget](msbuild.md#solver-budget). |
| `--rlimit <n>` | A deterministic work limit per obligation. |
| `--stats` | Add `elapsedMs`, `queries`, `memoryCacheHits`, `diskCacheHits` and `solverRuns`. Off by default, because it differs between runs. |
| `--profile` | Add per-obligation Z3 work counts and where each answer came from (solver, memory or disk cache). |
| `--no-warnings` | Hide warnings. |

Scoping with `--target` or `--clause` is safe: it narrows that one query, and is not a weakened build.

Proof answers are cached in memory and in the [signed disk cache](../guides/ci.md#caching-proofs), so an unchanged proof is not solved again.

### build

Runs `dotnet build` on a project or solution and presents its `CS*` and `VER*` diagnostics in the same layout. Arguments after `--` go to `dotnet build`.

```bash
verifiable-query build App.csproj -- -c Release
```

Options: `--no-warnings`, `--color`, `--format`, `--limit`, `--cursor`.

### list

Lists the `[Verifiable]` methods, `[Invariant]` members and constrained types that can be queried, with the number of preconditions and postconditions of each.

```bash
verifiable-query list --project App.csproj
```

### explain

```bash
verifiable-query explain VER102 VER105
verifiable-query explain --format json      # every rule
```

Gives each rule's `title`, `category`, `severity`, `why`, `fix`, a worked `example` (`before` / `after`) and the `codeFixes` that handle it. An unknown ID is exit `3`.

The project's tests run each worked example: `before` triggers the rule and `after` does not.

### fix

Runs the IDE code fixes from the command line.

```bash
verifiable-query fix --project App.csproj --rule VER004 --format json
verifiable-query fix --project App.csproj --apply
```

| Option | Meaning |
| --- | --- |
| `--rule <id>` | Only this rule. Fixes exist for `VER001`, `VER002`, `VER004`, `VER005`, `VER006` and `VER301`. |
| `--target <symbols>` | Only these symbols. |
| `--apply` | Write the fixes to disk, one at a time, re-checking after each. |

Without `--apply` each fix is returned as text edits: `file`, 1-based `start` / `end` (end exclusive, positions in the text before the fix) and `newText`.

### clauses

```bash
verifiable-query clauses <project-or-dir> [--manifest verifiable.clauses.json] [--out clauses.json]
```

See [The JSON report](../guides/spec-traceability.md#the-json-report).

### holes

```bash
verifiable-query holes <project-or-dir> [--manifest <path>] [--out <file>]
```

Prints `count` and `holes` (in file and line order; `[]` when there are none). Exit `1` if there is any hole. See [Holes](../guides/spec-traceability.md#holes-bodies-not-written-yet).

### lock

```bash
verifiable-query lock <project-or-dir> [--out verifiable.lock.json] [--symbols <pattern>]
verifiable-query lock <project-or-dir> --check [--out verifiable.lock.json] [--symbols <pattern>]
```

The output has `mode` (`write` or `check`).

- Writing prints `locked` (the entries now in the file), `refreshed` and `file`, with status `proved`.
- `--check` prints `locked`, `changed` (each with `symbol`, `display`, `clause`, `expected`, `actual`, `file`, `line`), `missing` and `unlocked`. Status `refuted` (exit `1`) on any change or missing member.
- Exit `3` for a load error, a missing lock with `--check`, or a malformed lock.

See [The contract lock](../guides/spec-traceability.md#the-contract-lock).

### one-answer

```bash
verifiable-query one-answer <project-or-dir> [--out report.json] [--symbol pattern] [--timeout ms] [--z3 path]
```

See [The one-answer check](../guides/spec-traceability.md#the-one-answer-check).

### attest

```bash
verifiable-query attest <project-or-sln-or-slnf-or-dir> [--out attestation.json] [--z3 <path>] [--rlimit <n>]
```

Exit `0` clean, `1` any finding, `2` only undecided proofs, `3` code that does not compile, `4` no Z3. See [Attestation for a release](../guides/ci.md#attestation-for-a-release).

### export

```bash
verifiable-query export <project-or-dir> [--out contracts.json] [--limit n] [--offset n | --cursor c]
```

Reads the sources and does not run the prover. See [Contract export format](contract-export.md).

### impact

```bash
verifiable-query impact --old before.export.json --project App.csproj --format json
verifiable-query impact --old before.export.json --new after.export.json --format json
```

See [See what a change breaks](../guides/changing-rules.md#see-what-a-change-breaks-impact).

### data

```bash
verifiable-query data --project App.csproj --type Booking --rows bookings.csv --format json
verifiable-query data --project App.csproj --type Booking --sql "select * from bookings" --connection "Data Source=app.db"
```

See [Check stored data against the rules](../guides/changing-rules.md#check-stored-data-against-the-rules-data).

### pack

```bash
verifiable-query pack --project App.csproj --target Schedule.CanBook --max-tokens 4000 --format json
verifiable-query pack --project App.csproj --clause C3 --format json
```

See [Context packs](../agents.md#context-packs-pack).

### describe

Lists every command with its options, its output schema and the schema file, plus the exit codes. `mcp` is listed with `null` for both, because it speaks JSON-RPC rather than writing one JSON result.

### tools

```bash
verifiable-query tools status [--format json]
verifiable-query tools install [z3] [--to <dir>] [--force]
```

See [Getting Z3 onto the machine](../guides/ci.md#getting-z3-onto-the-machine).

### mcp

```json
{ "mcpServers": { "verifiable": { "command": "verifiable-query", "args": ["mcp"] } } }
```

Serves every command except `build` and `mcp` itself as a Model Context Protocol tool over stdio. See [MCP server](../agents.md#mcp-server-mcp).

## Which files are read

Only the Verifiable generators' own output is skipped. A hand-written `*.g.cs` file is read like any other by `export`, `impact`, `pack`, `list`, `ask`, `fix`, `lock` and `one-answer`.
