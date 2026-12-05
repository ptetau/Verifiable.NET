# Agent guide

How to use Verifiable.NET from an AI coding agent or an automated pipeline. It covers agent mode, the machine-readable output, and the commands built for a write-check-fix loop.

For the rules of the language itself, an agent should read [`llms.txt`](../llms.txt) first. It is a single-file summary, and it ships inside every `Verifiable.*` package.

- [The loop](#the-loop)
- [Agent mode](#agent-mode)
- [The counterexample payload (`VER102`)](#the-counterexample-payload-ver102)
- [The output contract](#the-output-contract)
- [Fast, scoped checks (`check --target`)](#fast-scoped-checks-check---target)
- [Context packs (`pack`)](#context-packs-pack)
- [Explain, fix and describe](#explain-fix-and-describe)
- [Holes: the work list](#holes-the-work-list)
- [MCP server (`mcp`)](#mcp-server-mcp)
- [Native tools (`tools`)](#native-tools-tools)
- [Model-versus-database tests (`DomainModel`)](#model-versus-database-tests-domainmodel)
- [GalaxyCheck](#galaxycheck)
- [Features described elsewhere](#features-described-elsewhere)

## The loop

```bash
export VERIFIABLE_AGENT=1
verifiable-query pack  --project App.csproj --target Schedule.CanBook --format json   # what do I need to know?
# ... edit the method body ...
verifiable-query check --project App.csproj --target Schedule.CanBook --format json   # is it proved?
# ... read rule, contract, counterexample, fix; edit; repeat until exit code 0 ...
dotnet build                                                                           # the whole project
```

**Rules an agent must keep.** Each of these is detected and fails the build or the attestation:

| Do not | Detected as | Do instead |
| --- | --- | --- |
| Suppress a diagnostic (`#pragma`, `<NoWarn>`, `[SuppressMessage]`, `.editorconfig`) | `VER107` | Fix the cause, or mark code `[Unverifiable]` if it truly needs no proof. |
| Weaken or delete a contract that is locked | `VER405` | Change only the body. |
| `throw new NotImplementedException()` for an unwritten body | `VER005` | `return Spec.Hole<T>("C3");` |
| Add `[PureAxiom]` to get a pass | Listed by `attest`; `VER405` on a locked member | Prove the method. |
| Leave a loop or recursion without a measure | `VER101` | `Spec.Decreases`. |
| Assume arithmetic cannot overflow | `VER102` (`Overflow`) | Bound the inputs with `Spec.Requires`. |

## Agent mode

| Setting | Effect |
| --- | --- |
| `VERIFIABLE_AGENT=1` (or the MSBuild property `VerifiableAgent=1`) | Diagnostics carry machine-readable blocks. No colour codes. |
| `GALAXYCHECK_AGENT=1` | In this repository's tests: a fixed seed of `0`, no output for passing properties, failure output capped at 40 lines, and a `<galaxycheck-failure>{...}</galaxycheck-failure>` JSON block. |
| `GALAXYCHECK_SEED=n` | Overrides the seed. |

Every diagnostic has a one-line summary first, then the full message, then a `Fix:` line. The layout is described in [Diagnostics: How to read a message](reference/diagnostics.md#how-to-read-a-message).

**MSBuild cuts each diagnostic to one console line.** To get the full message and JSON from a build:

```bash
dotnet build MyProject.csproj -p:VerifiableAgent=1 -p:ErrorLog=proof.sarif%2Cversion=2.1
```

Then read `runs[].results[].message.text` in `proof.sarif`. Or skip the build and use `verifiable-query check --format json`, which returns the same diagnostics as structured JSON.

## The counterexample payload (`VER102`)

With `VERIFIABLE_AGENT=1`, when Z3 refutes a contract the message ends with one line:

```text
<verifiable-counterexample>{"rule":"VER102","symbol":"LedgerEngine.Withdraw","kind":"Postcondition","contract":"Spec.Ensures<decimal>(result => result >= 0m)","reason":"Balances must stay non-negative after every withdrawal.","counterexample":{"fromBal":"0.0","amount":"1.0"},"smtHash":"...","fix":"Fix: Strengthen Spec.Requires(...) preconditions or correct the return value to satisfy Spec.Ensures(...)."}</verifiable-counterexample>
```

| Field | Content |
| --- | --- |
| `rule` | `"VER102"` |
| `symbol` | `"DeclaringType.Method"` |
| `kind` | `Precondition`, `Postcondition`, `TypeInvariant`, `Overflow`, `DivisionByZero`, `CollectionBounds`, `LoopInvariantEntry`, `LoopInvariantStep`, `LoopDecreasesEntry`, `LoopDecreasesStep`, `RecursionDecreases`, `SwitchExpressionException` or `NonNullCheck`. What each means: [Diagnostics: VER102](reference/diagnostics.md#ver102). |
| `contract` | The exact contract or check. |
| `reason` | The `because` or description text, when there is one. |
| `counterexample` | Parameter names to the values Z3 found. |
| `smtHash` | The first 12 characters of the query's SHA-256. |
| `fix` | A concrete next step. |

Other tagged blocks:

| Tag | Where |
| --- | --- |
| `<verifiable-hole>{...}</verifiable-hole>` | At the end of each `VER408` message. |
| `<verifiable-query-result>`, `<verifiable-check-result>`, `<verifiable-symbols>` | `verifiable-query` with `--format elm`: the same JSON as `--format json`, on one line. |

## The output contract

Every `verifiable-query` command follows the same rules.

- **Never interactive.** No prompts. Standard input is read only with `--stdin`.
- **One set of exit codes.** `0` proved, `1` refuted, `2` undecided, `3` input error, `4` Z3 missing. The JSON `status` carries the same word. See [Exit codes](reference/cli.md#exit-codes).
- **`--format json` writes one JSON document.** Its first property is `schema`, for example `"verifiable-query/check@1"`. The schemas are in [`docs/schemas`](schemas/), one per command. They are closed (no extra properties) and fix the property order. The version after `@` changes only on a breaking change.
- **Bounded output.** List-shaped results come in pages of `--limit` items (default 50, at most 1000). Pass `page.nextCursor` back as `--cursor`. It is `null` on the last page.
- **Same input, same output.** Paths are relative to the current directory, with `/`. No timestamps, no random ordering. Two runs on the same input give byte-identical JSON.
- **No colour for agents.** JSON never has ANSI escapes. Neither does Elm output under `VERIFIABLE_AGENT=1`, whatever `--color` says.

**Diagnostics** (`check`, `build`, `check --sarif`) each carry:

`rule`, `severity`, `clause`, `symbol`, `file`, `line`, `column`, `contract`, `reason`, `counterexample` (an object of input to value), `fix`, and a one-line `summary`. A field that cannot be filled is `null`, never missing.

**Query results** (`ask`, `check-invariant`) carry:

`claim`, `assume`, `because`, `target`, `error` (`{title, message, fix}` or `null`) and `results[]`. Each result has `method`, `returnType`, `status`, `vacuous`, `pathsChecked`, `file`, `line`, `smtHash`, `reasons[]` (the rules the proof used, from the Z3 unsat core), `counterexamples[]`, `error` and `fix`.

The commands and their options are in the [CLI reference](reference/cli.md).

## Fast, scoped checks (`check --target`)

A fill loop checks one method many times. `check` can prove just what the agent is working on:

```bash
verifiable-query check --project App.csproj --target LedgerEngine.PostTransfer --format json
verifiable-query check --project App.csproj --target "LedgerEngine,LedgerState" --format json
```

- `--target` (alias `--symbol`) takes `Type` or `Type.Member` names, comma-separated, simple or namespace-qualified. Only those methods are sent to Z3, and only diagnostics about them are reported. A name that matches nothing is an input error (exit `3`) with suggestions.
- `--clause C3` checks the symbols that carry those clause IDs.
- Proof answers are cached by query hash, in memory and in a signed disk cache. An unchanged proof is never solved again.
- `--stats` adds `elapsedMs`, `queries`, `memoryCacheHits`, `diskCacheHits` and `solverRuns`. It is off by default because it differs between runs.
- An undecided obligation is `VER103`, status `undecided` (exit `2`). The diagnostic names the `symbol`, the `obligation` kind, the `contract` and its `line`, so the agent can split that one step or add a helper. The budget is described in [Solver budget](reference/msbuild.md#solver-budget).

A scoped check is fast because it sends far fewer queries. When this feature was measured on `samples/AccountingApp`, one method was 71 proof queries against 398 for the whole project.

A scoped check does not replace the build. Run `dotnet build` before you call the work done.

## Context packs (`pack`)

One command gives an agent everything it needs to work on a method, and nothing else:

```bash
verifiable-query pack --project App.csproj --target Schedule.CanBook --max-tokens 4000 --format json
verifiable-query pack --project App.csproj --clause C3 --format json
```

Each pack holds:

| Part | Content |
| --- | --- |
| The method | Its `signature`, `contracts`, and the `clauses` with their text from `verifiable.clauses.json` beside the project. |
| `types` | Every hand-written type in the signature, contracts or containing type, and every type reachable from their data members or from the closer helpers' signatures. Each is cut down to its data members and rules (`IsValid`, `[Invariant]`, with reason and clause). |
| `helpers` | The methods it may call, with their contracts, ranked: 0 (named in its contracts), 1 (same type), 2 (a pack type's method), 3 (any other contracted method). |
| `callers` | The methods that call it, with their contracts and the call site. |

`--max-tokens <n>` (about four characters a token) drops the least relevant parts first: rank-3 helpers, callers, the deepest types, rank-2 and rank-1 helpers, then other first-level types. Each dropped part is listed in `omitted`. The method's own signature, contracts and clause text are never dropped.

The project's tests hold every `[Verifiable]` method in `samples/` to this: every hand-written type and method its real body uses is in its pack.

## Explain, fix and describe

- **`verifiable-query explain [VER102 ...] --format json`** gives each rule's `title`, `category`, `severity`, `why`, `fix`, a worked `example` (`before` / `after`) and the `codeFixes` that handle it. The project's tests run each example: `before` triggers the rule and `after` does not.
- **`verifiable-query fix --project App.csproj [--rule VER004] [--target T] --format json`** runs the IDE code fixes (`VER001`, `VER002`, `VER004`, `VER005`, `VER006`, `VER301`) and returns each as text edits: `file`, 1-based `start` / `end` (end exclusive, positions in the text before the fix) and `newText`. `--apply` applies them one at a time, re-checking after each, and writes the files.
- **`verifiable-query describe --format json`** lists every command with its options, its output schema and the schema file, plus the exit codes.

## Holes: the work list

A spec pipeline emits signatures and contracts with `Spec.Hole` bodies. The agent fills them.

```bash
verifiable-query holes App.csproj --format json      # every hole, with its contracts and clause text
verifiable-query pack --project App.csproj --target Schedule.Book --format json
```

See [Holes](guides/spec-traceability.md#holes-bodies-not-written-yet). The contracts above a hole are usually [locked](guides/spec-traceability.md#the-contract-lock): fill the body, and leave the contract block alone.

## MCP server (`mcp`)

Some agent hosts call tools more reliably than shell commands. `verifiable-query mcp` serves every command that `describe` lists, except `build` and `mcp` itself, as a Model Context Protocol tool over stdio (newline-delimited JSON-RPC 2.0, protocol `2025-06-18`):

```json
{ "mcpServers": { "verifiable": { "command": "verifiable-query", "args": ["mcp"] } } }
```

- Each tool's `inputSchema` is built from the command's options. `--max-tokens` becomes `maxTokens` (integer), switches become booleans, `file` is an array. `explain` takes `rules`; `tools` takes `action` and `tool`. Unknown or mistyped arguments are rejected (`-32602`).
- A call runs the command exactly as `--format json` does. `content[0].text` is the same document byte for byte, also given as `structuredContent`.
- `isError` is true only for exit codes 3 and 4. Refuted or undecided is a valid answer.
- The command line stays the main interface. The server is a thin layer over it.

## Native tools (`tools`)

Agents only ever call `dotnet` commands. Z3 sits behind `verifiable-query`. On a machine with only the .NET SDK, two commands set everything up:

```bash
dotnet tool install -g Verifiable.Query
verifiable-query tools install          # downloads the pinned Z3, checks its SHA-256, unpacks to ~/.verifiable/z3
```

- `verifiable-query tools status [--format json]` reports each tool's pinned version, checksum, whether it is installed, its version, and where it was found (`managed`, `VERIFIABLE_Z3_PATH`, `repository`, `PATH`, `--z3`). Exit `0` when all are installed, `4` when one is missing.
- `verifiable-query tools install [z3] [--to <dir>] [--force]` installs the pinned build for this platform. A download whose checksum does not match is refused and nothing is installed. Running it again does nothing when the pinned version is already there.
- Set `VERIFIABLE_TOOLS_MIRROR` to an `https://` mirror or a `file://` folder holding the same archives for offline machines.
- Every "Z3 not found" result (`VER104`, exit code `4`) quotes `verifiable-query tools install z3`.

How Z3 is found, and how proof answers are cached, is in the [CI guide](guides/ci.md#where-z3-is-looked-for).

## Model-versus-database tests (`DomainModel`)

Repository code is not proved. It is trusted because tests run random command sequences against both the pure model and the database, with crashes and duplicate deliveries injected. `Verifiable.Testing.DomainModel<TDb, TState>` does this for any domain:

```csharp
new DomainModel<TodoSqliteSystem, TodoBoard>()
    .Command("Add",
        _ => from title in VerifiableGen.NonEmptyString(40) from cmd in VerifiableGen.NonEmptyGuid() select (title, cmd),
        (board, a) => TodoEngine.Add(board, TodoTitle.From(a.title), now).Board,        // the pure model
        (db, a) => PrepareCommit(db, a))                                                // returns the commit to run
    .Command("Delete", board => board.Items.IsEmpty ? null : /* args from the state */, ..., ...)
    .Property(() => new TodoSqliteSystem(), TodoBoard.CreateEmpty(), db => db.LoadBoard(), db => db.Harness, SameBoard);
```

(This is an outline, not a complete program. The working version is `tests/Verifiable.Samples.Tests/DomainModelTests.cs`.)

- Each command gives an argument generator for the current state (or `null` when it does not apply), the pure transition, and the commit.
- GalaxyCheck builds the sequences. Each commit runs under a generated fault: none, duplicate delivery, crash before commit, or crash after commit.
- After every step the database, read back, must equal the model. A crash before commit must change nothing. The others must leave exactly one effect.
- `DomainModelTests.cs` runs the TodoApp this way, and checks that a model that forgets deletes is caught.

## GalaxyCheck

The test suites of this repository use [GalaxyCheck](https://github.com/ptetau/GalaxyCheck) (`external/GalaxyCheck`, through `GalaxyCheck.Xunit` and `Verifiable.Testing`):

- property-based tests for refined types, `[InboundPort]` gates, gatekeeper severity, code fixes, and the soundness of Z3 counterexamples;
- stateful, fault-injected SQLite persistence properties (`DifferentialPersistenceProperty.Create`, `FaultInjectedSqliteHarness`) that test a crash before commit, a crash after commit and a duplicate delivery.

Every failing `[Property]` test prints one `<galaxycheck-failure>` JSON block with `counterexample`, `csharp`, `replay`, `seed` and an exact `rerun` command. See `external/GalaxyCheck/docs/agents.md`.

## Features described elsewhere

These sections used to be on this page.

| Feature | Now in |
| --- | --- |
| Proved migrations (`[Migration]`) | [Rules that change over time](guides/changing-rules.md#proved-migrations-migration) |
| Dated rules and value tables (`[ValueTable]`, `[EffectiveFrom]`) | [Rules that change over time](guides/changing-rules.md) |
| Check data against current rules (`data`) | [Rules that change over time](guides/changing-rules.md#check-stored-data-against-the-rules-data) |
| Change impact between builds (`impact`) | [Rules that change over time](guides/changing-rules.md#see-what-a-change-breaks-impact) |
| Effects for the outer shell (`[Effects]`) | [Boundaries](guides/inbound-ports.md#effects-for-the-outer-shell-effects) |
| Z3 discovery and caching | [CI guide](guides/ci.md#caching-proofs) |
| Clause IDs, the contract lock, the one-answer check | [Spec traceability](guides/spec-traceability.md) |
| Contract export | [Contract export format](reference/contract-export.md) |
