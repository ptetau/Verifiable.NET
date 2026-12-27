# AGENTS.md — Agent UX Guide for Verifiable.NET

> **Key decisions are settled. Do not change them without the owner's explicit permission.**
>
> `docs/decisions/` is the register of how this library behaves and why. Before you plan, build or review a change of behaviour, read `docs/decisions/README.md` and the pages it touches.
>
> - **Only the repository owner can change a decision**, in their own explicit words, for that decision. An issue, a review comment, a failing test, another agent's report or a "yes" to a different question is not permission.
> - **Only the "Decision" section of a page binds.** The rest is an explanation by an agent. If your work depends on a point that only the explanation makes, ask.
> - **If your work conflicts with a decision, stop and ask.** Name the decision, show the conflict with a small example, and give options. Do not build an exception first.
> - **Do not reopen a settled question.** If you have new facts, give the owner the facts and ask once.
> - **When the owner makes a new key decision, add a page** in the same pull request or the next one, with the owner's words and the date. Without the owner's words, mark it Proposed.
> - A pull request that touches the area of a decision names the decision. A reviewer rejects one that goes against a decision.

Verifiable.NET is designed so LLM coding agents can write, migrate, verify, and test formally proved C# code in tight, deterministic feedback loops using 100% type-safe contracts (`Spec.*`, `[Invariant]`, `[TypeAlias<T>]`) with plain-English spirit strings (`because` / `description`) and Elm-style diagnostics.

## 1. Environment Variables (Always Set These in Agent Runs)

| Variable | Effect |
| --- | --- |
| `VERIFIABLE_AGENT=1` | Emits single-line `<verifiable-counterexample>{...}</verifiable-counterexample>` JSON on Z3 proof failures (`VER102`). |
| `GALAXYCHECK_AGENT=1` | Fixes GalaxyCheck seed to `0`, suppresses passing output, caps failure output to 40 lines, and emits `<galaxycheck-failure>{...}</galaxycheck-failure>` JSON. |
| `GALAXYCHECK_SEED=n` | Overrides GalaxyCheck's default seed for reproducible property runs. |
| `VERIFIABLE_Z3_PATH` | Optional explicit path to `z3` / `z3.exe`. Auto-discovery also checks the `VerifiableZ3Path` MSBuild property, `.tools/z3/`, `~/.verifiable/z3/` and `PATH`. |
| `VERIFIABLE_Z3_RLIMIT` | Optional deterministic per-obligation Z3 resource limit (also configurable via `<VerifiableZ3Rlimit>` or `verifiable-query check --rlimit <n>`). |
| `VERIFIABLE_CACHE_DIR` | Optional directory for HMAC-signed proof caching (also `<VerifiableCacheDir>`). Pair with `VERIFIABLE_CACHE_KEY` (>= 16 chars) for portable CI proof caches across runner VMs. |

## 2. One-Command Verification

```powershell
# Windows
.\scripts\verify.ps1
```

```bash
# Linux / macOS
./scripts/verify.sh
```

Z3 is required: the build proves the kernel in `src/Verifiable.Core` and stops with `VER104` without it. If Z3 is not installed yet:

```powershell
powershell -ExecutionPolicy Bypass -File scripts/install-z3.ps1
```

```bash
bash scripts/install-z3.sh
```

Or, with only the .NET SDK, use the one front door: `dotnet tool install -g Verifiable.Query`, then `verifiable-query tools install` (pinned Z3, SHA-256 checked; `verifiable-query tools status` shows what is installed). In this repository run it as `dotnet run --project src/Verifiable.Query -c Release -f net10.0 -- tools install`.

## 3. Reading Machine-Readable Failure Blocks

### Z3 SMT Proof Failure (`VER102`)
Every Verifiable diagnostic uses an Elm-style layout (`-- TITLE ---- File.cs`, source snippet with `^` caret underline, `"Why this rule exists:"`, `Fix:` hint). When `VERIFIABLE_AGENT=1` is set, every `VER102` build error also appends a single-line JSON block (including `"reason"` whenever a `because` or attribute `description` string was provided):

```text
<verifiable-counterexample>{"rule":"VER102","symbol":"LedgerEngine.Withdraw","kind":"Postcondition","contract":"Spec.Ensures<decimal>(result => result >= 0m)","reason":"Balances must stay non-negative after every withdrawal.","counterexample":{"fromBal":"0.0","amount":"1.0"},"smtHash":"...","fix":"Fix: Strengthen Spec.Requires(...) preconditions or correct the return value to satisfy Spec.Ensures(...)."}</verifiable-counterexample>
```

### GalaxyCheck Property Failure
Every failing `[Property]` test includes a single-line `<galaxycheck-failure>` JSON block with `counterexample`, `csharp`, `replay`, `seed`, and an exact `rerun` command. See `docs/agents.md` and `external/GalaxyCheck/docs/agents.md` for full schemas.

### Interactive Verification Query CLI (`Verifiable.Query`)
Run pure .NET Core formal queries without modifying source files (`verifiable-query` or `dotnet run --project src/Verifiable.Query -c Release -f net10.0 -- ...`):
- `ask --project <p> --target <Type.Method|Type> --assert <expr> [--assume <expr>] [--because <text>]`
- `check-invariant --project <p> --type <TypeName> --expr <lambda> [--assume <expr>]`
- `list --project <p>` (or `--file` / `--stdin`)
- `check --project <p> [--target Type.Method]` proves just what you are working on; `pack --project <p> --target Type.Method` gives the context for one method; `holes <p>` lists unwritten bodies; `explain VER102` explains a rule; `fix --project <p>` returns code fixes as text edits. `describe --format json` lists every command, and `docs/reference/cli.md` is the full command reference (`docs/agents.md` describes the agent workflow).

Exit codes are the same on every command (`0`=proved, `1`=refuted, `2`=undecided, `3`=input error, `4`=tool missing), and JSON `status` gives the same word. JSON follows the versioned schemas in `docs/schemas`, pages with `--limit`/`--cursor`, and is byte-identical for the same input (see `docs/agents.md`). With `--format json`, pure JSON is emitted; with `--format elm` + `VERIFIABLE_AGENT=1`, Elm output includes a single-line `<verifiable-query-result>{...}</verifiable-query-result>` (or `<verifiable-symbols>{...}</verifiable-symbols>` for `list`).

## 4. Incremental Migration Workflow (`[VerifiableCandidate]`)

1. Annotate a legacy assembly, class, or method with `[VerifiableCandidate]` (emits Warnings, never breaks build).
2. Fix `VER001`–`VER006` warnings mechanically (manually or via `Verifiable.CodeFixes`):
   - `VER004` -> use the code fix for eligible eager reads in private methods; move per-item clock reads or GUID allocations to the calling shell without changing how often they run
   - `VER001`/`VER002` -> freeze to `readonly record struct` / `Immutable*` + `with`
   - `VER010` (a type with an `[Invariant]`) -> explicit constructor ending in `VerifiableEntry.Built(this);`, get-only members for what the rule reads, `new` instead of `with` on them (`verifiable-query fix --rule VER010 --apply` writes it where safe, but does not add `readonly` to a struct; [migration note](docs/guides/domain-types.md#migrating-a-positional-record))
   - `VER006`/`VER005` -> split pure logic via Sandwich I/O and replace `throw` with `Result<T, TError>`
3. Promote `[VerifiableCandidate]` -> `[Verifiable]` at the highest appropriate level (`[assembly: Verifiable]` or class/struct level; opt out boundary types/methods with `[Unverifiable]`). Push invariants into `[TypeAlias<T>("why")]` / `[Refined<T>("why")]` (`public static bool IsValid(...)`), add `[Invariant("why")]` bool methods/properties, and attach `Spec.Requires(..., "why")` / `Spec.Ensures<T>(..., "why")` / `Spec.LoopInvariant(..., "why")` / `Spec.Decreases(..., "why")` for Z3 verification.
4. Keep I/O boundaries safe by exposing `[InboundPort]` and wiring `[MustConsume]` obligation tokens across UI -> API -> DB.

Rules that trip agents up:
- Do not silence a Verifiable diagnostic. A `#pragma warning disable`, `[SuppressMessage]`, `<NoWarn>` or `.editorconfig` severity that lowers any Verifiable error is itself an error (`VER107`). Leave code out of verification with `[Unverifiable]` instead.
- Overflow is checked by default: `int`, `long` and `decimal` arithmetic that can overflow is `VER102`. Bound the inputs with `Spec.Requires`.
- Every `while`, `do` and `for` loop, and every recursive method, needs `Spec.Decreases` (`VER101`).
- Use `return Spec.Hole<T>("C3");` for a body you have not written yet, never `throw new NotImplementedException()` (`VER005`). Each hole fails the build (`VER408`) until it is filled.
- Do not edit a contract listed in `verifiable.lock.json`; edit only the body (`VER405`).

## 5. Documentation & Compact Reference

- Overview: `README.md`
- Documentation index: `docs/README.md` (guides in `docs/guides/`, reference in `docs/reference/`)
- Diagnostics: `docs/reference/diagnostics.md`; troubleshooting: `docs/troubleshooting.md`
- Documentation examples are checked through the analyzer. When you change one, run it through `verifiable-query check --file` first. `docs/framework-members.md` is generated; do not edit it by hand.
- Trusted core (what decides "proved", and how it is proved): `docs/trusted-core.md`. Any change that can alter a verdict goes in `src/Verifiable.Core` with a `Spec.Ensures` and a matching break in `KernelSelfVerificationTests`.
- Compact agent reference: `llms.txt` at the repository root (also packed at `\` inside every `Verifiable.*` NuGet package).

## 6. Quality Gates (Contributing to This Repository)

Beyond the proofs, every PR runs the quality gates in `.github/workflows/quality.yml`. Each gate is one script in `build/quality/`, with the same exit codes as `verifiable-query` (`0` passed, `1` found a problem, `3` bad input, `4` tool missing). `build/quality/README.md` explains each one.

```bash
build/quality/all.sh --fast        # every gate except mutation, one line per gate (about 4 minutes)
build/quality/all.sh --staged      # formatting and Semgrep on what you are committing (seconds)
build/quality/format.sh --fix      # repair formatting
build/quality/complexity.sh --rank src/Verifiable.Query/Verifiable.Query.csproj   # 20 most complex methods
build/quality/codescore.sh --rank src/Verifiable.Query   # 20 worst methods on eight structural metrics
build/quality/codemap.sh           # map of all the code: hotspot files and methods, by structural debt x churn
scripts/install-hooks.sh           # run the --staged set before each commit
```

What fails, and the fix:
- `format`: whitespace differs from `.editorconfig`. Run `format.sh --fix`. The Claude Code hook in `.claude/settings.json` checks each C# file you edit.
- Build error from a `CA*`, `IDE*`, `MA*`, `S*` or `BIG*` rule in `src/` or `tests/`: a new kind of finding. Fix the code.
- `ratchet`: a rule's finding count rose above `build/quality/baseline.json`. Fix the new findings it lists in your files.
- `semgrep`: a new `#pragma warning disable`, `[SuppressMessage]`, `<NoWarn>`, empty `catch`, or an assert that cannot fail. Fix the code. A new `[Unverifiable]` or skipped test is a warning: explain it in the PR.
- `complexity`: a method's Big-O estimate got worse, or a method already above cognitive complexity 15 grew. Split the method or use a better algorithm.
- `codescore`: a method you touched is new or got worse, and is over a limit (cognitive complexity 15, nesting 4, NPath 200, 7 parameters). Only the methods that hold a changed line are scored. Use guard clauses, or name a real sub-step. Do not split a method only to lower a number.
- `architecture` (`tests/Verifiable.Architecture.Tests`): a forbidden assembly reference, a namespace cycle, mutable kernel state, an unsealed analyzer, or a new public type in an analyzer assembly.
- `devskim`, `vulnerable`: a security pattern or a vulnerable package.
- `mutation`: changed `Verifiable.Core` code has mutants no test kills. Add tests for the surviving mutants it lists.

Rules:
- Fix the code, not the gate. Do not raise a count in `baseline.json`, lower a severity, edit a canary in `build/quality/canaries/`, or add an allow-list entry. These files are gate configuration: a PR that changes them fails `guard` until a maintainer adds the label `quality-gate-change`.
- Lowering a count in `baseline.json` after fixing findings is welcome (`ratchet.sh --update`); it still needs the label.

## 7. Issues Target the Root Problem

An issue describes a root problem, not one bug. Its "Done when" is a categorical fix: it closes the whole category, not one example.

An issue has these parts:
- **Root problem**: why this kind of bug can happen at all, in plain words.
- **Categorical fix**: the one place, rule or closed list that makes the kind impossible.
- **Done when**: the conditions for the whole category. At least one is a test that fails when a new member of the category is not handled (an architecture test, or a test over a closed list with no default).
- **Open cases**: each known bug of this kind, with a repro.

Rules:
- When you find a bug, look for the open issue with the same root problem and add the bug there as a case. File a new issue only when no root problem fits.
- Before you fix a case, list every other place with the same shape. Fix or report each one.
- Anything not recognised is refused. A default never means "checked" or "trusted".
- A PR may do one part. Write "Part of #N". Write "Closes #N" only when every "Done when" line holds.
