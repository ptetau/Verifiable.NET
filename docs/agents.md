# Agent UX Guide (`Verifiable.NET`)

Verifiable.NET pairs **Roslyn compile-time verification** with **GalaxyCheck property-based testing** so agents receive exact, actionable diagnostics on every build and test run.

## 1. Agent Mode (`VERIFIABLE_AGENT=1` + `GALAXYCHECK_AGENT=1`)

Run builds and tests with both variables enabled:

```powershell
$env:VERIFIABLE_AGENT = "1"
$env:GALAXYCHECK_AGENT = "1"
dotnet build Verifiable.NET.sln -c Release
dotnet test Verifiable.NET.sln -c Release --no-build
```

### Structured Counterexample JSON (`VER102`) & Elm Output
The first console line of every diagnostic carries a concise, actionable summary (including the obligation, method, and counterexample for `VER102`, or the failing contract/reason for `VER101`–`VER103`), followed by the full Elm-style block.
For the complete multiline message and JSON when MSBuild truncates diagnostics to one console line, run
`dotnet build MyProject.csproj -p:VerifiableAgent=1 -p:ErrorLog=proof.sarif%2Cversion=2.1`
and read the diagnostic entry's `message.text` under `runs[].results[]` in `proof.sarif`.

The gatekeeper, proof, constrained-type, `[MapTo]` and export diagnostics use an Elm-style layout (single-line console summary, `-- TITLE ---- File.cs` banner, numbered source excerpt with `^` caret underline, `"Why this rule exists:"`, and a concrete `Fix:` line).
When Z3 refutes a contract (`SAT`) with `VERIFIABLE_AGENT=1`, `Verifiable.Analyzers` outputs:
- Single-line console summary, Elm-style banner, source caret, optional `"Why this rule exists:"` (from `because` / attribute `description`), `Contract:`, and `Counterexample:` (`fromBal = 0.0`, `amount = 1.0`)
- A `Fix:` line naming the exact remediation
- A single-line `<verifiable-counterexample>{...}</verifiable-counterexample>` payload containing:
  - `rule`: `"VER102"`
  - `symbol`: `"DeclaringType.Method"`
  - `kind`: `"Precondition" | "Postcondition" | "TypeInvariant" | "Overflow" | "DivisionByZero" | "CollectionBounds" | "LoopInvariantEntry" | "LoopInvariantStep" | "LoopDecreasesEntry" | "LoopDecreasesStep" | "RecursionDecreases" | "SwitchExpressionException" | "NonNullCheck"`
  - `contract`: exact contract or check description
  - `reason` *(optional)*: human-readable `because` or attribute `description` string when present
  - `counterexample`: key-value map of parameter names to Z3 counterexample values
  - `smtHash`: 12-char prefix of the cached SMT-LIB2 SHA-256 query hash
  - `fix`: actionable fix string

### Every Diagnostic Ends With `Fix:`
Gatekeeper (`VER001`–`VER007`), SMT (`VER101`–`VER107`) and the constrained-type, `[MapTo]` and export diagnostics (`VER201`–`VER203`, `VER211`, `VER212`) include a single-line console summary, an Elm-style explanation, and a concrete `Fix:` guidance clause. Every rule, with its fix and a worked example, is also available from `verifiable-query explain <ID>`. See [`docs/manual.md`](manual.md#10-diagnostic-reference-ver001ver411) for the full list.

## 2. Z3 Discovery & Caching

`Z3SolverRunner` resolves Z3 in order:
1. `VERIFIABLE_Z3_PATH` environment variable
2. MSBuild `VerifiableZ3Path` property (`-p:VerifiableZ3Path=...`)
3. `.tools/z3/z3(.exe)` walking up from source file directory
4. `~/.verifiable/z3/z3(.exe)` (default target of `scripts/install-z3.ps1` and `scripts/install-z3.sh`)
5. `PATH`

If none is found, `VER104` stops the build: nothing was proved, so nothing may pass as verified. Set `<VerifiableAllowMissingZ3>true</VerifiableAllowMissingZ3>` to build without proofs on purpose (it becomes a warning).

Queries run over persistent `z3 -in` worker processes with `(echo "__VERIFIABLE_DONE__<nonce>")` sentinels (a fresh random nonce per query), a per-obligation `(set-option :timeout 2500)` (`VerifiableZ3TimeoutMs` or `check --timeout` changes it), and SHA-256 in-memory caching plus a signed disk cache in `<LocalApplicationData>/Verifiable/smt-cache-v2` (owner-only folder built before its key is written; a folder or key open to group/others, owned by another user (checked with `geteuid` on Unix), or a link, is never trusted; on Windows the folder gets a protected ACL for you, SYSTEM and Administrators, and a folder or key owned by anyone else or with an ACL entry for anyone else is moved aside and rebuilt; each entry carries an HMAC-SHA256 over its query hash and answer, keyed with a per-user secret; entries that fail to verify are ignored). The query hash includes the Z3 binary's resolved path, size and timestamp, plus the path, size, timestamp and SHA-256 of any `libz3` beside it or in `LD_LIBRARY_PATH`/`DYLD_LIBRARY_PATH`, checked on every query, so replacing Z3 (even behind a symlink) invalidates old answers. Worker processes are pooled by that same identity, not by path, so a replaced binary never reuses an old worker.

## 3. GalaxyCheck Integration (`external/GalaxyCheck`)

All test suites use **GalaxyCheck** (`https://github.com/ptetau/GalaxyCheck`) via `GalaxyCheck.Xunit` and `Verifiable.Testing`:
- Property-based tests (`[Property]`) for refined types, `[InboundPort]` gates, Gatekeeper severity parity, CodeFixes, and Z3 counterexample soundness.
- Stateful differential + fault-injected SQLite persistence properties (`DifferentialPersistenceProperty.Create`, `FaultInjectedSqliteHarness`) testing `PreCommitCrash`, `PostCommitCrashBeforeAck`, and `DuplicateDelivery` against WAL SQLite and append-only journal replay.

For full GalaxyCheck agent documentation, see `external/GalaxyCheck/docs/agents.md` and `external/GalaxyCheck/docs/llms.txt`.

## 4. `Verifiable.Query` CLI Agent Schema

`Verifiable.Query` (`verifiable-query`, a .NET tool) reads sources from `--project`, `--file` or `--stdin`. Its commands are `ask`, `check-invariant`, `check`, `build`, `list`, `clauses`, `holes`, `lock`, `one-answer`, `export`, `impact`, `pack`, `fix`, `data`, `explain`, `describe`, `tools` and `mcp`; the [command reference in the manual](manual.md#command-reference) lists each one's options, exit codes and schema. This section and the ones below describe how agents use them.

Every command follows one output contract (requirement R12):

- **Never interactive.** No prompts; stdin is read only with `--stdin`.
- **Exit codes, the same on every command** (JSON `status` carries the same word):

  | Exit | `status` | Meaning |
  | --- | --- | --- |
  | 0 | `proved` | Everything asked was proved; `check` found no errors. |
  | 1 | `refuted` | A claim was disproved, or `check` / `build` found proof or rule errors. |
  | 2 | `undecided` | The solver could not decide (`VER103`, `VER106`), or the solver could not decide a safety obligation of an `ask` query, and nothing was refuted. A safety obligation Z3 refutes (an overflow it found, say) makes `ask` refuted (`1`). |
  | 3 | `input_error` | Bad arguments, missing files, code that does not compile (`CS*`), or a malformed clause manifest (`VER404`). |
  | 4 | `tool_missing` | Z3 was not found (`VER104`). |

- **`--format json`** writes one JSON document to stdout. Its first property is `schema`, e.g. `"verifiable-query/check@1"`. The schemas are published in [`docs/schemas`](schemas/) (one per command: `check`, `query`, `list`, `clauses`, `export`, `holes`, `lock`, `one-answer`, `pack`, `fix`, `impact`, `data`, `tools`, `explain`, `describe`), are closed (no extra properties), and fix the property order. The version after `@` changes only on a breaking change.
- **Diagnostics** (`check`, `build`, `check --sarif`) each carry `rule`, `severity`, `clause`, `symbol`, `file`, `line`, `column`, `contract`, `reason`, `counterexample` (an object of input to value), `fix`, and a one-line `summary`. A field an analyzer cannot fill is `null`, never missing.
- **Query results** (`ask`, `check-invariant`) carry `claim`, `assume`, `because`, `target`, `error` (`{title, message, fix}` or `null`) and `results[]`, each with `method`, `returnType`, `status`, `vacuous`, `pathsChecked`, `file`, `line`, `smtHash`, `reasons[]` (from the Z3 unsat core), `counterexamples[]`, `error` and `fix`.
- **Bounded output.** List-shaped results (`diagnostics`, `list`) come in pages of `--limit` items (default 50, max 1000). Pass `page.nextCursor` back as `--cursor` for the next page; it is `null` on the last page.
- **Same input, same output.** File paths are relative to the current directory with forward slashes; there are no timestamps or random ordering. Two runs on the same input give byte-identical JSON.
- **No colour for agents.** JSON never has ANSI escapes, and neither does Elm output under `VERIFIABLE_AGENT=1`, whatever `--color` says.
- `--format elm` + `VERIFIABLE_AGENT=1` appends the same JSON on one line inside `<verifiable-query-result>`, `<verifiable-check-result>` or `<verifiable-symbols>` tags.

### Proved migrations (`[Migration]`)

`[MapTo]` handles one-to-one projections. Splitting a type, or merging two, needs a mapping that cannot silently drop a case (requirement R8):

```csharp
[Verifiable]
public static class Migrations
{
    [Migration(Drops = new[] { "stay.Notes", "guest.Name" })]
    public static NewStay Merge(OldStay stay, OldGuest guest) =>
        new NewStay(stay.Nights > 14 ? 14 : stay.Nights, guest.Age >= 18 ? stay.Guests : 1);
}
```

- The prover assumes every invariant of the old values and checks every invariant of the new one, so a mapping that breaks a new invariant fails as `VER102` (`obligation: TypeInvariant`) with an old value as the counterexample.
- A migration must be static, in `[Verifiable]` code, and return the new type for every input — not nullable, not `Result` — or it is `VER112`.
- A migration may assume only the old types' rules, so a `Spec.Requires` / `Spec.RequiresWhen` (or `[NonDefault]` on a parameter) is also `VER112`: old values outside the precondition would have no proved mapping. Handle them in the body instead (for example `old.Nights > 14 ? 14 : old.Nights`). `Spec.Ensures` is fine.
- Every stored field of an old type (record parameters and auto-properties) must be read or named in `Drops` (`"Field"`, or `"parameter.Field"` in a merge); one that is neither is `VER113`. A `Drops` entry that does not exist, or that the mapping reads, is `VER114`.
- What counts as reading a field: `old.Field` in the body, outside contracts (a field mentioned only in a `Spec.*` contract or `nameof` is not read). Passing the whole old value to a helper counts the fields that helper reads, followed through helpers that are non-virtual methods with a body in the same project and take the same type. Any other use of the whole value (a local copy, `with`, a parameter of another type, a method in another assembly) counts as reading none of it, so those fields must be listed in `Drops`.

### Dated rules and value tables (`[ValueTable]`, `[EffectiveFrom]`)

Prices, limits and plan tiers change over time (requirement R6). Keeping them in tables keyed by a "from" date turns most changes into table edits.

```csharp
[ValueTable<decimal>("2026-01-01", 100, To = "2026-06-30")]
[ValueTable<decimal>("2026-07-01", 120)]
public static partial class NightlyRate { }
```

- Rows go on a static partial class. Each applies from its date (inclusive) until the next row starts, or until its `To`. The generator adds `[Verifiable]` `For(DateOnly date)`, plus `FirstDayNumber` (and `LastDayNumber` when the last row has a `To`). The lookup's contracts give the value for each range (one `Spec.EnsuresWhen` per row), so callers prove against the table.
- `[ValueTable("2026-01-01", 3)]` takes the value's type from the literal (`int`, `long`, `double`, `bool`, `string`); `[ValueTable<decimal>(...)]` sets it, for `decimal` in particular, since attributes cannot hold decimal literals.
- A gap is `VER204`, an overlap or repeated start date `VER205`, both naming the dates and pointing at the row; a table that cannot be read is `VER206`.
- Versions of a rule: mark methods in a static partial class `[EffectiveFrom("2026-07-01", Rule = "Cleaning")]`. Each version is an ordinary method, proved on its own; a generated `Cleaning(DateOnly asOf, ...)` calls the one in force. Repeated dates, differing signatures, `ref`/`out`/`in` parameters or a non-partial class are `VER207`.
- The dispatcher's contract is what callers prove against. It requires a date on or after the first version (`Spec.Requires(asOf.DayNumber >= ..., "Rule Cleaning applies from 2026-01-01.")`): before that no version applies, so such a call is rejected. It then repeats each version's preconditions (the leading `Spec.Requires` / `Spec.RequiresWhen`) and postconditions as `Spec.RequiresWhen` / `Spec.EnsuresWhen` guarded by that version's dates, with the version's parameters renamed to the dispatcher's (the first version's names). So a call on 2026-08-01 must meet the 2026-07-01 version's `Requires`, and may use its `Ensures`. A version contract that reads a local variable cannot be repeated and is `VER207`.
- Like the value-table lookup, the dispatcher's body is generated and not analysed: it calls exactly the version whose dates hold, so its contract holds when the versions are proved.
- The generator exports the contracts of `For` and of the dispatcher in the contract metadata, so callers in other assemblies are held to the same date preconditions and may rely on the same postconditions.
- `[ValueTable]`, `[EffectiveFrom]` and `[Migration]` accept a `Clause` property, but no check reads it yet. Put clause IDs on the versions' contracts instead.

### Check data against current rules (`data`)

Before a narrowing change ships, find out how many records fail and which rule they fail (requirement R9).

```bash
verifiable-query data --project App.csproj --type Booking --rows bookings.csv --format json
verifiable-query data --project App.csproj --type Booking --sql "select * from bookings" --connection "Data Source=app.db" --format json
verifiable-query data --project App.csproj --type Nights --rows nights.json --format json
```

- The project is compiled in memory and its real `IsValid` and `[Invariant]` code runs, so the check is exactly what the code enforces.
- Rows come from CSV (header row; quoted fields), a JSON array (of objects, or of plain values for a constrained type), or a SQLite query. A record is built from the columns matching its constructor's parameters (case-insensitive); other columns are assigned to matching settable or `init` properties after construction, and a column that matches neither is an input error (exit `3`) naming it. An enum value that is not a declared member (or, for `[Flags]`, a combination of declared flags) fails the row as a `conversion`; constrained-type columns are checked with their own `IsValid`. A row's invariants are checked only once its fields are valid.
- The result (schema `data@1`) gives `rows`, `failedRows`, and per rule: `kind` (`isValid`, `invariant`, `conversion`), `clause`, `reason`, `failures` and up to five sample rows. Exit `1` when any row fails.

### Change impact between builds (`impact`)

After a spec change, people need to know what broke and why (requirement R7). It reads the contract export (R2).

```bash
verifiable-query export App.csproj --out before.export.json            # before the change
verifiable-query impact --old before.export.json --project App.csproj --format json
verifiable-query impact --old before.export.json --new after.export.json --format json
```

- Contracts are paired by symbol and kind, and by clause where that is unambiguous. Each change (schema `impact@1`) is `added` or `removed`, or, decided by Z3, one of four kinds. `widened`: the old rule implies the new, so it accepts more, and code that relied on the old limit may break. `narrowed`: the new rule implies the old, so it accepts less, and old data may break. `equivalent`: both. `changed`: neither.
- `unknown` carries a `note`. Integer division, calls other than single-expression helpers, quantifiers and non-numeric values are not compared yet; they are reported, never guessed.
- Impact compares meaning, not just text. The export lists, per contract, what it depends on (`dependencies`): the values of source constants it names (`Limits.MaxNights`), the bodies of the helpers it calls, and the rows of the value tables it looks up. Z3 reads constants and single-expression helpers by their values, so `MaxNights` going from 30 to 14 is `narrowed` although the contract text is unchanged. For a multi-statement helper or a value table, a contract whose text is unchanged but whose dependency changed is reported as `changed` (or `unknown`) with a `note` naming the dependency; it is never skipped. The result parameter's name does not matter: `r => r >= 0` and `price => price >= 0` are `equivalent` (and, with the same text otherwise, not reported at all).
- Given the new sources, `brokenProofs` lists every proof that now fails. Each lists the changed contracts it `dependsOn`: its own, its callees', and the rules of the types it uses. File paths are relative to the project. Exit `1` when any proof broke.

### Explain, fix and describe (`explain`, `fix`, `describe`)

Agents fix faster from an exact edit than from prose (requirement R15).

- `verifiable-query explain [VER102 ...] --format json` gives each rule's `title`, `category`, `severity`, `why`, `fix`, a worked `example` (`before` / `after`) and the `codeFixes` that handle it (schema `explain@1`). A test runs each worked example: `before` triggers the rule and `after` does not.
- `verifiable-query fix --project App.csproj [--rule VER004] [--target T] --format json` runs the IDE code fixes (VER001, VER002, VER004, VER005, VER006, VER301) and returns each as text edits: `file`, 1-based `start` / `end` (end exclusive, positions in the text before the fix) and `newText` (schema `fix@1`). `--apply` applies them one at a time, re-checking after each, and writes the files.
- `verifiable-query describe --format json` lists every command with its options, its output schema and the schema file, plus the exit codes (schema `describe@1`). `mcp` is listed with `null` for both, because it speaks JSON-RPC rather than writing one JSON result.

### Context packs (`pack`)

One command gives an agent everything it needs to work on a method, and nothing else (requirement R13). To work through the holes, list them with `verifiable-query holes` and pack each one by its method:

```bash
verifiable-query pack --project App.csproj --target Schedule.CanBook --max-tokens 4000 --format json
verifiable-query pack --project App.csproj --clause C3 --format json
```

Each pack (schema `pack@1`) holds:

- the method's `signature`, `contracts`, and the `clauses` with their text from `verifiable.clauses.json` beside the project;
- `types`: every hand-written type in the signature, contracts or containing type, and every type reachable from their data members or from the closer helpers' signatures, each cut down to its data members and rules (`IsValid`, `[Invariant]`, with reason and clause);
- `helpers`: the methods it may call, with their contracts, ranked 0 (named in its contracts), 1 (same type), 2 (a pack type's method), 3 (any other contracted method);
- `callers`: the methods that call it, with their contracts and the call site.

`--max-tokens <n>` (about four characters a token) drops the least relevant parts first — rank-3 helpers, callers, the deepest types, rank-2 and rank-1 helpers, then other first-level types — and lists each in `omitted`. The method's own signature, contracts and clause text are never dropped.

A test holds every `[Verifiable]` method in `samples/` to this: every hand-written type and method its real body uses is in its pack.

### Fast, scoped checks (`check --target`)

The fill loop checks one method many times, so `check` can prove just what an agent is working on (requirement R14):

```bash
verifiable-query check --project App.csproj --target LedgerEngine.PostTransfer --format json
verifiable-query check --project App.csproj --target "LedgerEngine,LedgerState" --format json
```

- `--target` (alias `--symbol`) takes `Type` or `Type.Member` names, comma-separated, simple or namespace-qualified. Only those methods are sent to Z3, and only diagnostics about them are reported. A name that matches nothing is an input error (exit `3`) with suggestions.
- Proof answers are cached by query hash, in memory and in a signed disk cache, so an unchanged proof is never re-solved. `--stats` adds `elapsedMs`, `queries`, `memoryCacheHits`, `diskCacheHits` and `solverRuns`; it is off by default because it differs between runs.
- `--timeout <ms>` sets the per-obligation solver timeout (default 2500). A timeout is `VER103`, status `undecided` (exit `2`), and the diagnostic names the `symbol`, the `obligation` kind (`Postcondition`, `Overflow`, `LoopInvariantStep`, ...), the `contract` and its `line`, so the agent can split that one step or add a helper.
- Measured on `samples/AccountingApp` (4 cores) when the scoped check was added: one method was 71 proof queries against 398 for the project. Warm, it took about 0.7 s in-process and about 3.3 s as a fresh process, most of which is .NET and compiler start-up.

### Effects for the outer shell (`[Effects]`)

"The system sends ..." sentences need a pattern that keeps the domain pure (requirement R10). Declare the effects once:

```csharp
[Effects]
public partial interface IBookingEffects
{
    void SendConfirmation(string email, int bookingId);
    void ChargeCard(int bookingId, decimal amount);
}
```

- The generator emits a closed union `BookingEffect` (one sealed record per effect, e.g. `BookingEffect.ChargeCard(BookingId, Amount)`), factories `BookingEffects.ChargeCard(...)` for verified code to call (the prover does not lower constructors of derived records, so use the factories rather than `new`), and `BookingEffectDispatch.HandleAsync` / `HandleAllAsync` (returning `ValueTask`, plus synchronous `Handle` / `HandleAll` when all effects are `void` without a `CancellationToken`) for the shell.
- Pure code returns effects as values, e.g. `ImmutableList<BookingEffect>`. The shell implements `IBookingEffects`, so a missing handler — including for a newly added effect — is a compile error (`CS0535`).
- Effects must return `void`, `Task`, or `ValueTask`, be non-generic, without `ref`/`out`, with at most one optional trailing `CancellationToken` (stripped from the pure union record and factory so verified code never sees it), with distinct names, on a non-nested partial interface; otherwise `VER208`. An effect may not have a default body or be `static` (`VER208`): a default body would let old shells compile and the effect would silently do nothing.
- The union is closed. Only its generated cases override its abstract member `OnlyTheGeneratedCasesMayDeriveFromThisUnion`, so another record deriving from it is a compile error (`CS0534`); another assembly cannot override that member at all. A type in the same project that overrides it anyway is `VER209`, and the union's copy constructor (which C# requires to be protected) throws for any type but the generated cases. `with` on a case works as usual.

### Model-versus-database tests (`DomainModel`)

The repository code is not proved; it is trusted because random command sequences run against both the pure model and the database, with crashes and duplicates injected (requirement R11). `Verifiable.Testing.DomainModel<TDb, TState>` does this for any domain:

```csharp
new DomainModel<TodoSqliteSystem, TodoBoard>()
    .Command("Add",
        _ => from title in VerifiableGen.NonEmptyString(40) from cmd in VerifiableGen.NonEmptyGuid() select (title, cmd),
        (board, a) => TodoEngine.Add(board, TodoTitle.From(a.title), now).Board,        // the pure model
        (db, a) => PrepareCommit(db, a))                                                // returns the commit to run
    .Command("Delete", board => board.Items.IsEmpty ? null : /* args from the state */, ..., ...)
    .Property(() => new TodoSqliteSystem(), TodoBoard.CreateEmpty(), db => db.LoadBoard(), db => db.Harness, SameBoard);
```

- Each command gives an argument generator for the current state (or `null` when it does not apply), the pure transition, and the commit. GalaxyCheck builds the sequences; each commit runs under a generated fault (none, duplicate delivery, crash before commit, crash after commit), and after every step the database read back must equal the model. A crash before commit must change nothing; the others must leave exactly one effect.
- `tests/Verifiable.Samples.Tests/DomainModelTests.cs` runs the TodoApp this way, and checks that a model that forgets deletes is caught.

### MCP server (`mcp`)

Some agent hosts call tools more reliably than shell commands (requirement R17). `verifiable-query mcp` serves every command that `describe` lists, except `build` and `mcp` itself, as a Model Context Protocol tool over stdio (newline-delimited JSON-RPC 2.0, protocol `2025-06-18`):

```json
{ "mcpServers": { "verifiable": { "command": "verifiable-query", "args": ["mcp"] } } }
```

- Each tool's `inputSchema` is built from the command's options: `--max-tokens` becomes `maxTokens` (integer), switches become booleans, `file` is an array; `explain` takes `rules`, `tools` takes `action` and `tool`. Unknown or mistyped arguments are rejected (`-32602`).
- A call runs the command exactly as `--format json` does: `content[0].text` is the same document byte for byte, also given as `structuredContent`. `isError` is true only for exit codes 3 and 4; refuted or undecided is a valid answer.
- The command line stays the main interface; the server is a thin layer over it.

### Native tools (`tools`)

Agents only ever call `dotnet` commands; native tools sit behind `verifiable-query` (requirement R16). Today that is Z3; APE (SWI-Prolog) for the pipeline's ACE step will join it once its packaging is decided.

On a machine with only the .NET SDK, two commands set everything up:

```bash
dotnet tool install -g Verifiable.Query
verifiable-query tools install          # downloads Z3 5.3.3, checks its SHA-256, unpacks to ~/.verifiable/z3
```

- `verifiable-query tools status [--format json]` reports each tool's pinned version, checksum, whether it is installed, its version, and where it was found (`managed`, `VERIFIABLE_Z3_PATH`, `repository`, `PATH`, `--z3`). Exit `0` when all are installed, `4` when one is missing.
- `verifiable-query tools install [z3] [--to <dir>] [--force]` installs the pinned build for this platform. A download whose checksum does not match the manifest is refused and nothing is installed. Re-running is a no-op when the pinned version is already there.
- Set `VERIFIABLE_TOOLS_MIRROR` to an `https://` mirror or a `file://` folder holding the same archives for offline or air-gapped machines.
- Every "Z3 not found" result (`VER104`, query exit code `4`) quotes `verifiable-query tools install z3`.

