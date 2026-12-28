# Build settings

MSBuild properties, environment variables and `.editorconfig` keys that the analyzers read.

- [MSBuild properties](#msbuild-properties)
- [Solver budget](#solver-budget)
- [Environment variables](#environment-variables)
- [`.editorconfig` keys](#editorconfig-keys)
- [Files picked up automatically](#files-picked-up-automatically)
- [Packages](#packages)

## MSBuild properties

Set these in the project file, in `Directory.Build.props`, or on the command line with `-p:Name=value`.

```xml
<PropertyGroup>
  <VerifiableClosedEnums>true</VerifiableClosedEnums>
</PropertyGroup>
```

### What is proved

| Property | Default | Effect |
| --- | --- | --- |
| `VerifiableClosedEnums` | off | `true`: a non-`[Flags]` enum only takes its declared members. See [Enums](language.md#enums). |
| `VerifiableNonDefaultImmutableArrays` | off | `true`: assume `ImmutableArray<T>` values are never `default`, and check that none is passed or returned. See [`[NonDefault]`](../guides/domain-types.md). |
| `VerifiableRequireOneAnswer` | off | `true`: run the [one-answer check](../guides/spec-traceability.md#the-one-answer-check) in the build (`VER410`, `VER411`). |
| `VerifiableMaxSpecClauses` | `3` | How many top-level `&&` clauses a contract may have before `VER301`. |
| `VerifiableEnforceInboundBoundary` | off | `true`: report `VER008` when unproved code may break the facts a proved member assumes at entry, for example by bypassing a generated port or gate. A project with `.cshtml` files (Razor Pages, MVC) [cannot turn this on yet](diagnostics.md#ver008). See [Boundaries](../guides/inbound-ports.md#enforce-the-boundary-ver008). |
| `VerifiableRuntimeBoundaryChecks` | off | `true`: check at run time, where each proved member starts, every fact its proof assumes there (the build defines `VERIFIABLE_RUNTIME_CHECKS`): `Spec.Requires` and `Spec.RequiresWhen` stay in the compiled code, and each proved member's generated entry guard (`VerifiableEntry.<Member>(...)`, its first statement) checks non-null references, closed enums, `[NonDefault]` arrays, type rules and `[Invariant]` rules of the receiver, the parameters and all their parts, but for what a construction check already read of a class with a rule. `VER009` reports a member that needs a guard and does not start with it. See [Runtime boundary checks](../guides/inbound-ports.md#runtime-boundary-checks). |

### Opt-outs (each weakens the build's guarantee)

| Property | Effect |
| --- | --- |
| `VerifiableAllowMissingZ3` | `true`: a missing Z3 is a `VER104` warning, not an error. Nothing is proved in that build. The warning stays a warning under `TreatWarningsAsErrors`. |
| `VerifiableAllowWeakenedProofs` | `true`: `VER107` is a warning, not an error. Every weakening is still listed. The warning stays a warning under `TreatWarningsAsErrors`. |
| `VerifiableScope` | `Type` or `Type.Method` names, separated by `;` or `,`: prove only these. Every other `[Verifiable]` method builds unproved, so a set scope is reported as `VER107`. Leave it unset. Use `verifiable-query check --target` to narrow a check instead. |

[`verifiable-query attest`](../guides/ci.md#attestation-for-a-release) reports the first two as findings.

### Solver and cache

| Property | Default | Effect |
| --- | --- | --- |
| `VerifiableZ3Path` | set by `Verifiable.Z3` | Path to the Z3 executable. |
| `VerifiableZ3Rlimit` | see below | A fixed amount of solver work per proof obligation (Z3's `rlimit`). A whole number from 0. `0` turns the work limit off and leaves only a time limit: `VerifiableZ3TimeoutMs`, or 2500 ms when that is not set. |
| `VerifiableZ3TimeoutMs` | see below | A wall-clock time limit per proof obligation, in milliseconds (1 to 600000). |
| `VerifiableZ3MemoryMB` | 1024 | A memory cap for each Z3 process, in MB (1 to 1048576). Z3 gets it as `-memory:N`. See [Memory budget](#memory-budget). |
| `VerifiableCacheDir` | `<LocalApplicationData>/Verifiable/smt-cache-v2` | Folder of the signed proof cache. See [Caching proofs](../guides/ci.md#caching-proofs). |
| `VerifiableIdeLiveProving` | unset | `cache-only`: in IDE design-time builds, answer proof checks from the cache only and never start Z3. Ignored in real builds. See [The IDE](../guides/ci.md#the-ide). |

### Output

| Property | Effect |
| --- | --- |
| `VerifiableAgent` | `true` or `1`: the same machine-readable output as `VERIFIABLE_AGENT=1`. See the [agent guide](../agents.md). |

## Solver budget

Each proof obligation gets a budget. When Z3 uses it up without an answer, the result is `VER103`.

**The default is a work limit, not a time limit.** Z3 counts its own steps (`rlimit`), so the same proof gets the same verdict on a fast and on a slow machine.

| Case | Work limit (`rlimit`) | Wall-clock backstop |
| --- | --- | --- |
| Default | 15,000,000 | 30 s |
| Default, for a query that uses a regular expression | 50,000,000 | 60 s |

The backstop only catches a solver that has stalled.

**Changing the budget.** The first rule that applies wins:

| You set | Result |
| --- | --- |
| `VerifiableZ3Rlimit` (or `check --rlimit`, `attest --rlimit`) | That work limit. The wall-clock limit is `VerifiableZ3TimeoutMs` if you set one, otherwise the backstop above. |
| The `VERIFIABLE_Z3_RLIMIT` environment variable (1 or more) | The same, from the environment. |
| Only `VerifiableZ3TimeoutMs` (or `--timeout`) | A wall-clock limit and no work limit. Verdicts then depend on machine speed. One exception: a timeout of exactly 2500 is treated as "not set". |
| Nothing | The defaults above. |

Prefer raising `VerifiableZ3Rlimit` when one proof needs more room. Better still, make the proof easier: see [Troubleshooting](../troubleshooting.md#the-solver-cannot-decide-ver103).

<a id="memory-budget"></a>
**Memory budget.** The work limit counts steps, not memory, so one query can still use gigabytes (for example, a model with a very long string). Every Z3 process the prover starts has a memory cap, 1024 MB by default. Set `VerifiableZ3MemoryMB` to change it. A value that is not a whole number from 1 to 1048576 is ignored and the default applies; there is no "no limit" setting.

When Z3 passes the cap, the obligation is `VER103` with the message "Z3 ran out of its N MB memory budget". It is never reported as proved, and the signed proof cache never stores it, so it is tried again on the next build. To fix it, bound the string or array lengths the proof needs (a `Spec.Requires` on `Length`), or raise the cap.

The cap is per Z3 process. Up to four Z3 processes (at most one per CPU core) run at the same time for one project, so the worst case is four times the cap: 4 GB at the default. On a small CI runner, lower it. The cap is part of the cache key, so changing it makes the cache start again.

**Second tries.** A query Z3 leaves undecided is tried again on a fresh solver, each time with half the budget (at least 1,000,000 steps, or 500 ms):

1. with a tactic that turns floating-point terms into bits up front (as Z3 does by itself for a query with no integers), when the query has `double`, `float` or `Half` values;
2. with Z3's int-blasting bit-vector solver, when the query converts between integers and bit-vectors (for example a collection size under `[CheckedArithmetic]`);
3. with a preprocessing tactic.

The budget is part of the cache key. Changing it re-runs the proofs.

## Environment variables

| Variable | Effect |
| --- | --- |
| `VERIFIABLE_Z3_PATH` | Path to the Z3 executable. Checked first. See [Where Z3 is looked for](../guides/ci.md#where-z3-is-looked-for). |
| `VERIFIABLE_Z3_RLIMIT` | Work limit per obligation, as above. |
| `VERIFIABLE_CACHE_DIR` | Folder of the signed proof cache. |
| `VERIFIABLE_CACHE_KEY` | A secret of at least 16 characters. Makes the proof cache portable between CI machines. See [Sharing the cache between CI runners](../guides/ci.md#sharing-the-cache-between-ci-runners). |
| `VERIFIABLE_AGENT` | `1`: machine-readable blocks in diagnostics, and no colour. See the [agent guide](../agents.md). |
| `VERIFIABLE_TOOLS_MIRROR` | An `https://` mirror or `file://` folder for `verifiable-query tools install`. |
| `NO_COLOR` | Turns off colour in `verifiable-query` output. |

## `.editorconfig` keys

| Key | Effect |
| --- | --- |
| `verifiable.max_spec_clauses` | The `VER301` limit. |
| `verifiable.non_default_immutable_arrays` | `true` or `false`, per file: overrides `VerifiableNonDefaultImmutableArrays` for that file. |
| `dotnet_diagnostic.VER301.severity`, `dotnet_diagnostic.VER302.severity` | The severity of the two contract-quality suggestions. |

Do not lower the severity of an error-level `VER` diagnostic here. That is reported as [`VER107`](diagnostics.md#ver107).

## Files picked up automatically

The package adds these files from the project folder to `AdditionalFiles`, unless the project already lists a file of that name:

| File | Purpose |
| --- | --- |
| `verifiable.clauses.json` | The [clause manifest](../guides/spec-traceability.md#the-manifest). |
| `verifiable.lock.json` | The [contract lock](../guides/spec-traceability.md#the-contract-lock). |

## Packages

| Package | Contents |
| --- | --- |
| `Verifiable.NET` | The usual single reference: `Verifiable.Contracts`, `Verifiable.Generators`, `Verifiable.Analyzers`, `Verifiable.CodeFixes` and `Verifiable.Z3`. |
| `Verifiable.Contracts` | The attributes, the `Spec.*` API, `Result<T, TError>` and `MarshalResult<T>`. No dependencies. |
| `Verifiable.Analyzers` | The gatekeeper rules and the Z3 prover. |
| `Verifiable.Generators` | The source generators: constrained types, ports, projections, effects, dated rules, contract metadata. |
| `Verifiable.CodeFixes` | The IDE code fixes. |
| `Verifiable.Z3` | Z3 for `win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, `osx-x64` and `osx-arm64`. Sets `VerifiableZ3Path`. |
| `Verifiable.Query` | The `verifiable-query` command-line tool (`dotnet tool install -g Verifiable.Query`). Not part of `Verifiable.NET`. |
| `Verifiable.Testing` | Test helpers: GalaxyCheck generators, `DomainModel` for model-versus-database tests, fault-injected persistence helpers. Not part of `Verifiable.NET`. |

No package is on NuGet.org yet. Every package, including the components, is attached to each GitHub release.

Projects can target .NET 8, 9, 10 or 11.
