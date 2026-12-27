# Plan: `VER008` in every build (proved code is consumed safely or not at all)

Base: `origin/main` a1bf2d6. S7a and S4b assumed merged where said. Scratch copy:
`/tmp/claude-0/s/706829890863/scratchpad/planb/repo`. Paths below are under `src/Verifiable.Analyzers/` unless said.
**[ran]** built or run. **[read]** code only. **[judged]** my call.

## 0. Short answer

- The idea ("report where the unchecked thing happens") is **right for most facts and unsound as stated**.
- **Largest hole:** a `default` that .NET or generic code makes. There is no place in the source that "makes" it.
  10 such programs throw with the option off; today all 10 are reported at the use; 7 of them have no report at any
  making site. [ran]
- It becomes sound with a second rule: **report every way unchecked code can obtain a hidden `default`** (question 1).
- Samples: 448 reports (246 lines). Under the idea, 7 are left that are real, and 4 are a false alarm to fix. [ran]

## 1. Is the idea sound?

The argument that makes it work is induction, not the constructor check alone: in a build where the analyzer runs,
every unproved member is held to the rule, so a value it receives, stores or returns is good unless some unproved place
made a bad one. So the use needs no check **if every making place is reported or checked**.

Facts assumed at entry: `CageEntryFact.cs`; the walk is `CageEntryContract.cs:246-310` (parameters, receiver) and
`Describe` `:339-464` (parts).

| Fact | Way unproved code breaks it | With S4b and the idea | Verdict |
|---|---|---|---|
| `Spec.Requires` | direct call, delegate, `[InboundPort]` call, virtual or interface call | call site (`InboundBoundaryAnalyzer.cs:352-375`, delegate `:167-191`) | sound. Limit: overrides are searched only in this compilation (`:381-396`, `:720`) [read]; reflection |
| TypeRule, Invariant | `new`/`with`/JSON with bad values | constructor check throws | sound at one level |
| | a write of `Value` | reported in every build (`AliasValueWrites`) | sound |
| | `default` written, `new S()`, `new T[n]`, unset field | reported (`:199-299`) | sound |
| | **`default` handed out by .NET or generic code** | nothing | **hole 1** |
| NonNull | `null` passed as an argument | stays at the use: C#'s flow state (`CertainValues.IsStatedNotNull`, `:177`); 2 such findings in the samples | keep |
| | `null!` or nullable-off write into a part (`new R(null!)`, `r.P = null`) | must be reported at the write; today only seen at the use | new report |
| | arrays: `(new string[1])[0]` passed | accepted **today** with the option on [ran] | hole 2 |
| ClosedEnum | cast `(Color)9`, enum arithmetic, unchecked parameter of a framework callback | cast is a making site: report it; callbacks are a limit | new report |
| NonDefaultArray | as hidden `default` | as hole 1 | hole 1 |

Each hole the brief named:

| Hole | Report where | Ran |
|---|---|---|
| `FirstOrDefault`, `GetValueOrDefault`, `Find`, `TryGetValue` out, `Array.Resize` | at the call that hands it out (new) | a, b, g, j: throws; no making report |
| generic user code: `default(T)`, `new T[n]`, then a list | at the call that instantiates `T` (new). `docs/reference/diagnostics.md:253` says generic bodies are not looked into | c, d, e: throws; none |
| `new T()` constraint, `Activator.CreateInstance<T>` | already reported (`AnalyzeConstructedTypeArguments`, `:661`) | h, i: reported |
| mutable collection or array changed later | the changing write is a making site. A ruled member whose content the rule reads is `VER010` after S4b | n: null into `string[]` element, accepted today |
| plain record with a null part | at the construction or write (new). Unset members: `AnalyzeUnsetMembers`, `LibraryUnsetMembers.cs` | read; open cases of #364 (#445, #447) |
| nullable-off code | at the write or argument (new for parts; arguments exist) | q: `null` passed, accepted today |
| assembly with no analyzer or an older version | at the call that returns a ruled value from an unrecorded assembly (new, same test as `LibraryUnsetMembers`) | k: library returns `default`; reported today at the use only |
| type arguments | covered by the generic rows | |
| delegates, interfaces | call site and method group, as today | r: reflection-made delegate is a limit |
| deserializer | ruled type: its constructor runs and checks. A DTO holding a ruled struct: reported as storage (`:286-299`). Items inside collections: limit | f: reported (`Dto.Id`) |
| `Unsafe`, reflection, `dynamic` | documented limit; run-time entry check | p, r: throws |
| **consumer with no analyzer** | **nothing can report**. NuGet analyzers do not flow through a referencing library by default [read, not run] | the repo's own test projects have none; question 2 |

Probe programs: ten `default` cases (a-j) and eight others (k-r), a `Square`-like ruled struct in S4b form. a-k, p and r
threw `DivideByZeroException` or passed a bad value with the option off.

## 2. The findings today, by kind [ran]

Method: scratch copy with `VER008` as a warning, SARIF log, unique sites (line and column). Test projects got an analyzer
reference for the count; **today they have none, so nothing is reported in them**.

### Samples: 448 sites, 246 lines, 9 files

| Kind | Count | Under the idea |
|---|---|---|
| Use: read or call on a value, only facts about `this` (`MarshalResult` 72, `Result` 41, UI state 56, ...) | 394 | gone |
| Use: value passed as an argument (`LedgerUiState.State`, `CreatePendingCommit`, ...) | 30 | gone (2 are null items of a generated `Raw*` DTO) |
| Use: `==`/`!=` on ids | 8 | gone |
| Use: `ToString` on an alias | 5 | gone |
| `Spec.Requires` called directly | 7 | stays, all real: `OnCommitConfirmed` 5 (Todo) + 1 (Accounting, `Home.razor:185`), `ReadUnchecked` 1 (`PricingEngine.cs:195`) |
| "library does not record what its constructor leaves unset" (`RawTodoItem`, `RawTodoBoard`) | 4 | **false alarm** on generated DTOs; fix |

### Repository `src`: 5 sites (would break the build when on)

- `Verifiable.Testing/VerifiableGen.cs:42-54`: 4 use-side, gone.
- `Verifiable.Query/ContractDependencies.cs:113`: `a.ToString()` on an `AttributeData` is reported as
  `QueryTimeoutMs.ToString`, because a virtual call counts every proved override (`:381-396`). **False alarm** for any
  `object.ToString/Equals/GetHashCode` call. Not in the coordinator's list.

### Tests that consume proved code

| Project | Sites | Of which use-side (gone) | Stays | Test methods with a finding |
|---|---|---|---|---|
| Samples.Tests | 508 | 446 (+3 false `Raw*`) | 56 direct `[InboundPort]` calls, 2 `[Invariant]` constructions, 1 `Requires` | 21 of 27 `[Fact]`/`[Property]` |
| Core.Tests | 112 | 62 (closed enum) | 47 `Requires`, 3 delegates | 40 of 42 |

With no off switch, a test project that runs the analyzer must call through `*Port` with raw values, or through a
`[Verifiable]` helper in the test project that checks the condition first. A test that passes bad input to proved code
on purpose can then only do so through a port. A port does not help Core.Tests: the kernel has no ports.

### The repository's analyzer tests with the option forced on [ran]

| Project | Failed | What |
|---|---|---|
| Analyzers | 29 of 8359 | 22 `ConstructionRouteTests` cells (now refused), 2 `MemberWriteTests` (extra `VER008`), 2 `RuledConstructionTests` (`AValidValue_IsBuiltAndAccepted` is a false alarm), 2 `AliasDefaultTests.OtherCodeIsNotRefused`, 1 opt-in-not-set test |
| Query | 1 of 293 | `CheckReadsTheProjectsOptIn("false")`; did not build before the `ContractDependencies.cs:113` edit |
| CodeFixes | 0 of 115 | |

Docs: 80 C# blocks, but only 5 compile alone, so `check --file` cannot count them. Not measured.

### Another false alarm the idea does not remove

`new Id(5)` of a type in the S4b form is reported "directly constructs or mutates `Id`, which declares `[Invariant]`
rules" (`AnalyzeInvariantMutation`, `:661-690`). [ran] The done-when line says a checked construction is not reported.
Skip it for a type that `RuledShape.Of` passes.

## 3. The way forward for each report

Today [read]: one code fix, `ScaffoldInboundPortCodeFixProvider` (only `VER008_UsePort`). It renames the target and keeps
the arguments, but the port takes raw values and returns `MarshalResult<T>` (`InboundPortGenerator.cs:1082-1100`), so for
a domain-typed argument the result likely does not compile (`CodeFixTests.cs:445` covers primitives only).
`verifiable-query fix` builds the analyzer with no build properties (`FixCommand.cs:30`), so it never sees the opt-in
reports. Razor files: the line is right, but the Elm code frame shows generated text, and a fix cannot edit them.

Message shape: title, one sentence, `Why`, `Write:` with compilable code, taken from the real names.

| Kind | Message (Elm, plain words) | Code it says to write | Quick fix |
|---|---|---|---|
| `Requires` | "`Engine.Confirm` needs `<condition>`, and nothing here shows it." | a `[Verifiable]` method that tests the condition | adds `TryConfirm` next to the target: `if (<condition>) return Confirm(a, b); return Spec.Hole<T>("C1");` or `return null` for a nullable result; renames the call. The hole keeps the build red until the other branch is decided |
| Direct port call | "Call the port; it checks your values." | `var r = EnginePort.M(raw...); if (!r.IsValid) ...` | repair the existing fix: only offer it when the arguments are wire values; otherwise offer the `Try` helper |
| Delegate | "Whoever calls this delegate is not checked." | the delegate over `TryM`, or a lambda in `[Verifiable]` code | adds `TryM` and uses it |
| Written `default`, `new S()`, `new T[n]`, unset member | "This `S` is all zeros and breaks `<rule>`." | `S.From(...)`, `required`, or an initializer | `required` on the member; otherwise `S.From(<hole>)` |
| Hidden `default` (new) | "`FirstOrDefault` can hand back a `default` `S`." | `.Cast<S?>().FirstOrDefault()` then `is { } x` | that rewrite; for `TryGetValue`, move the use inside the `if` |
| `null!`, nullable-off, cast to closed enum (new) | "This puts null where `R.Name` says it cannot be." | `?? throw new ...`, `#nullable enable`, or `Enum.IsDefined` | removes `!` and adds `?? throw` |
| Alias `Value` write, checked `default` | unchanged | | exists as text only today; add `From(...)` |

A test must list every `FixKind` and fail when one has no fix (`Theory` over the `FormatVer008` cases,
`VerifiableDescriptors.cs:503`).

Calls that no port can carry, and what the agent does:

| Call | Why | Do |
|---|---|---|
| a `Result` parameter | the port loses the value (#419) | until #419: pass the payload and the error as two parameters |
| UI state (`TodoUiState`) | a port takes raw DTOs and returns `MarshalResult<T>`; the state would be marshaled again | a proved method. Tried: `TodoUiEngine.OnReceipt(state, receipt)` that tests and then confirms or fails builds [ran] |
| `[Unverifiable] async` caller, Razor | cannot be proved | move the `if` into that proved method; the async code calls it |
| static helper without `[InboundPort]`, instance member, generic method, constructor, `ref struct` argument | no port is generated or it cannot take the value | proved method, or make the helper proved. `TryReadBinStockFast`: remove `[Unverifiable]`, return `int?`; builds [ran] |

## 4. Settings and tools

| Thing | Today [read] | After |
|---|---|---|
| `VerifiableEnforceInboundBoundary=true` | turns it on (`InboundBoundaryAnalyzer.cs:58-70`) | ignored silently |
| `=false` | off | ignored, plus `VER107` "this setting no longer turns anything off" [judged]. Remove from `CompilerVisibleProperty` only if that report is dropped |
| `[VerifiableCandidate]` | caller side: held like any other; `VER008` is an error even there (`isCandidate: false`) | unchanged: a candidate that calls proved code gets the error. A candidate target is not proved, so calls to it are not reported. Say this in `AGENTS.md`, which says candidates never break a build |
| `.editorconfig`, `NoWarn`, pragma on `VER008` | `VER107`/`VER110` (`ProofSuppressionAuditor.cs:71-90`) | unchanged |
| `VerifiableAllowWeakenedProofs=true` | turns `VER107` into a warning | **this is an off switch**; make it not cover `VER008` (follows from the decision) |
| `[Unverifiable]` on the caller | still held | unchanged |
| `check` | reads the project's opt-in (`Program.Commands.cs:577`); `check --file` has none | always on; delete `InboundBoundaryOf` (`AttestCommand.cs:66-85`) |
| `attest` | forwards the property (`AttestCommand.cs:63`) | delete from the list |
| `LibraryUnsetMembers` | `enforced` parameter | always on |

## 5. Performance [ran, noisy machine]

Seven sample projects, `--no-incremental --no-dependencies`, one at a time, other agents running (load 4 to 9).

| Run | off (s) | on (s) | Change |
|---|---|---|---|
| with the 448 reports printed, 3 runs at load under 6 | 18.0, 19.2, 19.9 | 24.0, 23.9, 25.3 | about +25% |
| reports not created, 4 runs | 26.3, 21.3, 19.7, 30.9 | 26.8, 24.6, 35.2, 25.0 | median about +9%, spread larger than that |

The analyzer's own time (`ReportAnalyzer`) goes from under 0.1 s to 1 to 4.4 s per project, more than the prover in the
two server projects. **Not shown to be within 10%.** Cause [read]: `ParameterFacts`/`ReceiverFacts` walk the type again at
every call site (`InboundBoundaryAnalyzer.cs:404-447`). The idea removes most of those walks. Re-measure on an idle
machine in B7; if still over, cache the facts per (member, settings).

## 6. Slices

All add-or-lift work lands while the rule is still opt-in, so `main` stays green. Lines are estimates [judged].
Tier 2 = changes verdicts.

| ID | Scope | Files | ~Lines | First failing test | Verdicts (option on) | Tier | Waits for |
|---|---|---|---|---|---|---|---|
| B1 | False alarms: virtual `object` members; generated `Raw*` DTOs of a library; Elm frame for Razor | InboundBoundaryAnalyzer.cs, LibraryUnsetMembers.cs, ConstructionSets.cs, VerifiableDescriptors.cs | 200 | `object.ToString()` beside an alias is reported | lifts | 2 | now |
| B2 | Port carries a `Result` (#419) | InboundPortGenerator.cs | 300 | the lost value of #419 | #419's choice | 2 | now |
| B3 | Hidden `default` reports (question 1), casts to closed enum, returns from unrecorded assemblies | new HiddenDefaults.cs | 350 | programs a, b, c, d, e, g, j, k report at the making site | new refusals | 2 | now; wording after question 1 |
| B4 | Null made into a part: `!`, nullable-off, array of references | InboundBoundaryAnalyzer.cs or new NullSources.cs | 250 | `new R(null!)` with no use; `(new string[1])[0]` | new refusals | 2 | now |
| B5 | Way forward: messages, `Try` helper fix, repair the port fix, `fix` sees the reports, fix-per-kind test | VerifiableDescriptors.cs, CodeFixes/, Query/FixCommand.cs | 400 (split fix/text if over) | a `FixKind` with no fix | none | 1 | now |
| B6 | Samples: proved `OnReceipt` methods, `ReadUnchecked` without `[Unverifiable]`, tests through ports | samples/, Samples.Tests | 120 | samples build with the option on has 7 errors | none | 1 | now |
| B7 | **Stop reporting at the use** (receiver and argument facts, except null arguments); no report on a checked construction; measure and cache | InboundBoundaryAnalyzer.cs, CertainValues.cs, CageEntryContract.cs | 250 (mostly deletions) | a port result read with `.Value` is reported | lifts | 2 | **S7a, S4b, B3, B4** |
| B9 (before B8) | Checks follow a verified library into dependents (owner: A). Ship the analyzer through `buildTransitive` (package already has a props file there); decide what loads in a dependent (boundary rule only, no Z3); PrivateAssets=all; build time; add the owner's answer to 0002 | Verifiable.NET.csproj, build/Verifiable.NET.props | ? | dependent with a bad call builds with no error | new refusals in dependents | 2 | B7 |
| B8 | On: drop the property, `check`, `attest`, the weakened-proofs hole, docs (`diagnostics.md#ver008`, `inbound-ports.md`, `msbuild.md`, `AGENTS.md`, `llms.txt`), the failing expectations | as section 4 | 150 | a build with no setting accepts a direct `Requires` call | all `VER008` | 2 | all |

- **Why B7 waits:** without S4b a ruled value can be built without its check, so dropping the use report is unsound.
- B7 needs a list of verdict changes in the PR: every `ConstructionRouteTests` cell that goes from refused to accepted
  must show the report at its making site instead.
- B8 changes test expectations (about 30 analyzer and Query tests); the brief rules need the issue to say so.
- `KernelSelfVerification`: none of this is in `Verifiable.Core` [judged; check `docs/trusted-core.md` for B7].

## 7. Owner questions

**Q1. A `default` that no line of yours writes. What should the compiler do?**

```csharp
var first = openOrders.FirstOrDefault();   // empty list: OrderId is 0, which its rule forbids
Engine.Close(first);                       // Engine.Close was proved assuming OrderId >= 1
```

- **A. Refuse any generic or library call that can hand unchecked code such a value, unless the call is on a list of
  safe ones (indexer, `First`, `foreach`, ...)** [recommended: a missing list entry is only a false alarm, never a hole;
  it matches "we support the subset and nothing more"]. Cost: some good calls are refused until listed; the noise on
  real code is not measured yet (B3 measures it first).
- B. Refuse only a named list of default makers (`...OrDefault`, `Try...` out, `Array.Resize`, ...). Quiet; a maker that
  is not listed is accepted and silently breaks the proof.
- C. B, plus every proved member checks its own struct arguments for `default` when it starts, in every build. Cheap and
  catches all of the top-level cases, but it is a run-time throw, not a compile error.

**Q2. A project that does not run the analyzer is not held at all. Is that acceptable?**

```text
Shop.Domain   references Verifiable.NET        (proved code)
Shop.Tests    references only Shop.Domain      -> calls Engine.Close(default): no error
```

- **A. Document it as a limit, with the run-time entry check as the cover; make no promise for such projects**
  [recommended for this work: it needs no packaging change, and the repo's own test projects are in this case].
- B. Make the analyzer follow the reference, so every dependent project is held, test projects too. Not tried: I do not
  know that NuGet and project references allow it without a step by the library author.

## 8. Ran and read

- Ran: sample and solution builds with `VER008` as a warning; probe programs; two sample rewrites; Analyzers, Query and
  CodeFixes tests with the option forced on; the timing runs.
- Read only: the settings table, the quick-fix code, the port generator, NuGet flow, `attest`.
- Not done: no slice written; Architecture, Generators, Core and Samples tests not run with the option forced on;
  quality gates not run; hidden-default noise (Q1 A) not measured.
