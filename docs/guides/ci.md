# CI, caching, attestation and the IDE

The proofs run inside `dotnet build`. A CI job that builds the project has verified it. This page covers the parts around that.

- [A minimal CI job](#a-minimal-ci-job)
- [Getting Z3 onto the machine](#getting-z3-onto-the-machine)
- [Bring your own Z3](#bring-your-own-z3)
- [Building without Z3 on purpose](#building-without-z3-on-purpose)
- [Weakened checks (`VER107`)](#weakened-checks-ver107)
- [Caching proofs](#caching-proofs)
- [Keeping results the same on every machine](#keeping-results-the-same-on-every-machine)
- [Attestation for a release](#attestation-for-a-release)
- [A ready-made attestation workflow](#a-ready-made-attestation-workflow)
- [The one-answer check in CI](#the-one-answer-check-in-ci)
- [Reading results in a pipeline](#reading-results-in-a-pipeline)
- [The IDE](#the-ide)

## A minimal CI job

With the `Verifiable.NET` package, nothing extra is needed. Z3 comes with the package for `win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, `osx-x64` and `osx-arm64`.

```yaml
# GitHub Actions
steps:
  - uses: actions/checkout@v4
  - uses: actions/setup-dotnet@v4
    with:
      dotnet-version: 10.0.x
  - run: dotnet build -c Release
```

The build fails when:

| Cause | Diagnostic |
| --- | --- |
| A proof fails | `VER102` |
| The solver cannot decide a proof | `VER103` |
| Code cannot be modelled | `VER101`, `VER006` |
| Z3 is missing | `VER104` |
| A check was suppressed or lowered | `VER107` |
| A body is still a hole | `VER408` |
| A locked contract changed | `VER405`–`VER407` |

## Getting Z3 onto the machine

You only need this when you do not use the `Verifiable.Z3` package (which `Verifiable.NET` brings), or when you use the CLI on its own.

```bash
dotnet tool install -g Verifiable.Query
verifiable-query tools install          # downloads the pinned Z3, checks its SHA-256, unpacks to ~/.verifiable/z3
verifiable-query tools status           # shows what is installed and where it was found
```

- A download whose checksum does not match is refused, and nothing is installed.
- Running `tools install` again does nothing when the pinned version is already there. `--force` reinstalls. `--to <dir>` picks the folder.
- `tools status` exits `0` when every tool is installed and `4` when one is missing.
- For offline or air-gapped machines, set `VERIFIABLE_TOOLS_MIRROR` to an `https://` mirror or a `file://` folder that holds the same archives.

### Where Z3 is looked for

In this order:

1. the `VERIFIABLE_Z3_PATH` environment variable;
2. the `VerifiableZ3Path` MSBuild property (the `Verifiable.Z3` package sets it);
3. `.tools/z3/` in the source folder, or up to six folders above it;
4. `~/.verifiable/z3/` (where `verifiable-query tools install` puts it);
5. `PATH`.

## Bring your own Z3

If your build agents already provide Z3, you can leave out the `Verifiable.Z3` package:

1. Reference `Verifiable.Contracts`, `Verifiable.Analyzers`, `Verifiable.Generators` and `Verifiable.CodeFixes` at matching versions, instead of `Verifiable.NET`. Take the component `.nupkg` files from the GitHub release assets and put them in your own feed.
2. Make Z3 findable: put `z3` on `PATH`, set `VERIFIABLE_Z3_PATH`, or pass `-p:VerifiableZ3Path=/absolute/path/to/z3`.

The analyzer package makes its MSBuild properties visible to the compiler by itself. You do not need to write `CompilerVisibleProperty` entries.

## Building without Z3 on purpose

If Z3 cannot be found, `VER104` stops the build, because nothing was proved.

To build without proofs on purpose (for example on a machine that only packs):

```xml
<PropertyGroup>
  <VerifiableAllowMissingZ3>true</VerifiableAllowMissingZ3>
</PropertyGroup>
```

`VER104` is then a warning, and stays one under `TreatWarningsAsErrors` or `-warnaserror`. [Attestation](#attestation-for-a-release) reports this setting as a finding.

## Weakened checks (`VER107`)

Anything that lowers a proof check, or another Verifiable error such as a hole or a changed locked contract, is reported by `VER107`. That report is a build **error**.

What counts:

- `<NoWarn>` or `-nowarn`;
- `#pragma warning disable`;
- `[SuppressMessage]`;
- an `.editorconfig` or `.globalconfig` severity, including category and all-analyzer settings;
- a ruleset;
- lowering `VER107` itself, even to a warning;
- `<VerifiableScope>`, which proves only the methods it names and lets the rest build unproved.

To prove a few methods while you work, use `verifiable-query check --target` or `--clause`. That narrows one query and is not reported.

A project that has to weaken a check on purpose, for example during a migration, sets:

```xml
<PropertyGroup>
  <VerifiableAllowWeakenedProofs>true</VerifiableAllowWeakenedProofs>
</PropertyGroup>
```

`VER107` is then a warning, and stays one under `TreatWarningsAsErrors` or `-warnaserror`. Each weakening is still listed in the build output.

**Limits of `VER107`.** It is a diagnostic like any other, so it has gaps:

- It can itself be switched off project-wide: `<NoWarn>VER107</NoWarn>`, `dotnet_diagnostic.VER107.severity = none`, `dotnet_analyzer_diagnostic.severity = none`, or an `[assembly: SuppressMessage]` with no target. (A pragma or member attribute that names `VER107` is still reported.)
- It cannot see `<RunAnalyzers>false</RunAnalyzers>` or `<RunAnalyzersDuringBuild>false</RunAnalyzersDuringBuild>`. Then no analyzer runs, so neither do the proofs.
- It cannot see a `DiagnosticSuppressor` in another analyzer package.
- `<WarningsNotAsErrors>` is not reported. It only stops a warning from being promoted, and cannot lower the proof checks, which are errors already.
- It only checks projects with `[Verifiable]` code, and file-level settings only in files that declare it.
- When several settings apply to one ID, a weakening one can be reported even if another overrides it.

For a release, [`verifiable-query attest`](#attestation-for-a-release) closes these gaps.

## Caching proofs

Proof answers are cached by a hash of the query. An unchanged proof is never solved twice.

| Cache | Where | Notes |
| --- | --- | --- |
| Memory | The compiler process | Lives as long as the build server. |
| Disk | `<LocalApplicationData>/Verifiable/smt-cache-v2` | Each entry is signed (HMAC-SHA256) with a per-user key. Entries that fail to verify are ignored. |

To move the disk cache, set the `VERIFIABLE_CACHE_DIR` environment variable or the `<VerifiableCacheDir>` property.

**Safety of the disk cache.**

- The folder is created owner-only before the key is written.
- A folder or key that group or others can open, that another user owns, or that is a link, is never trusted. On Windows the folder gets a protected ACL for you, SYSTEM and Administrators; one owned by anyone else, or with an ACL entry for anyone else, is moved aside and rebuilt.
- The query hash includes the identity of the Z3 binary (its resolved path, size and timestamp, and any `libz3` beside it or on the library path). Replacing Z3 makes old answers unusable.
- The cache is as safe as your user account. Code that runs with access to the key can forge entries.

### Sharing the cache between CI runners

The per-user key does not exist on a fresh runner VM, so a restored cache folder would be ignored. For CI, set a secret:

| Variable | Value |
| --- | --- |
| `VERIFIABLE_CACHE_DIR` | A folder your CI cache step saves and restores. |
| `VERIFIABLE_CACHE_KEY` | A secret of at least 16 characters. |

With `VERIFIABLE_CACHE_KEY` set:

- entries are signed with a key derived from the secret, so they stay valid on another machine;
- entries written without the secret are rejected;
- Z3 is identified by the SHA-256 of its binary and libraries, not by its path and timestamp.

```yaml
# GitHub Actions
env:
  VERIFIABLE_CACHE_DIR: ${{ github.workspace }}/.verifiable-cache
  VERIFIABLE_CACHE_KEY: ${{ secrets.VERIFIABLE_CACHE_KEY }}
steps:
  - uses: actions/cache@v4
    with:
      path: .verifiable-cache
      key: verifiable-proofs-${{ github.sha }}
      restore-keys: verifiable-proofs-
  - run: dotnet build -c Release
```

Anyone who knows the secret can forge cache entries. Treat it like any other CI secret, and do not expose it to builds of untrusted pull requests.

## Keeping results the same on every machine

By default each proof gets a fixed amount of solver **work** (a Z3 resource limit), not a fixed amount of time. A slow CI runner and a fast laptop reach the same verdict.

If you set `<VerifiableZ3TimeoutMs>` to a wall-clock timeout, verdicts depend on machine speed: a proof that passes locally may be `VER103` on a slower runner. Prefer `<VerifiableZ3Rlimit>` when a proof needs a larger budget. See [Solver budget](../reference/msbuild.md#solver-budget).

## Attestation for a release

A build can be told to skip the checks: `<RunAnalyzers>false</RunAnalyzers>`, `<NoWarn>VER107</NoWarn>`, an `.editorconfig` severity, a third-party `DiagnosticSuppressor`. `attest` gives a release one record that it was verified cleanly.

```bash
verifiable-query attest <project-or-sln-or-slnf-or-dir> [--out attestation.json] [--z3 <path>] [--rlimit <n>]
```

What it does:

- It compiles the sources in process with only the Verifiable analyzers and generators. None of the settings above applies to it.
- It proves with the project's own `VerifiableClosedEnums`, `VerifiableNonDefaultImmutableArrays`, `VerifiableRequireOneAnswer` and `VerifiableMaxSpecClauses`.
- Separately, it reads the project file, every `Directory.Build.props` and `.targets` above it, its ruleset and its `.editorconfig` / `.globalconfig` files, and judges them by the same rules as `VER107`.
- A solution (`.sln`) or solution filter (`.slnf`) attests each of its projects, except test projects (those that reference `Microsoft.NET.Test.Sdk` or set `IsTestProject`).
- It reads the project's `<Using Include="..." />` items as global usings, like the SDK's implicit usings.

| Exit | When |
| --- | --- |
| `0` | Verified cleanly. |
| `1` | Any finding (below). |
| `2` | Only undecided proofs (`VER103`, `VER106`). |
| `3` | The code does not compile. |
| `4` | Z3 is missing. |

**Findings** (each fails the attestation, and is listed in `findings` and on standard error):

- a setting, `#pragma` or `[SuppressMessage]` that weakens a check;
- `<RunAnalyzers>false</RunAnalyzers>` or `<RunAnalyzersDuringBuild>false</RunAnalyzersDuringBuild>`;
- `VerifiableAllowWeakenedProofs` or `VerifiableAllowMissingZ3`;
- a hole (`VER408`);
- a changed locked contract (`VER405`–`VER407`);
- a clause of `verifiable.clauses.json` that no checked construct carries (`VER402`);
- a refuted proof, or any other Verifiable error.

**What the attestation records.** It is written to `--out` or standard output, also when attest fails. The schema is `verifiable-query/attest@1` ([`attest.v1.schema.json`](../schemas/attest.v1.schema.json)).

- The Verifiable.NET version, and the name, version and SHA-256 of each Verifiable.NET assembly that ran.
- The Z3 version and the SHA-256 of its executable, and of any `libz3` it loads.
- For each project: the SHA-256 of every source file; the checking properties used; every verified method, every `[PureAxiom]` and every `[Unverifiable]` type or member (by documentation ID, file and line); the clause coverage; the lock file with its hashes.
- The findings.
- `subjectDigest`: one SHA-256 over the tool, solver and project records.

The same sources, settings and tools give the same bytes on every run and in any folder. Paths are relative to the target's folder, with `/`. There is no time stamp and no machine path.

**Limits.**

- The project files are scanned, not evaluated. A setting under any `Condition` counts. A property passed on the command line (`-p:RunAnalyzers=false`) is not seen. So attest the build configuration you ship.
- It compiles with the .NET base libraries only: no NuGet packages and no ASP.NET Core, Blazor or other framework references. A project that needs them (a web host, a Blazor client, a database layer) does not compile there and exits `3`. Attest the project that holds the verified code, such as a domain library, not the host. A `.slnf` that lists a host project therefore exits `3`.
- The attestation records hashes. It is not signed. Sign it, or store it where the build cannot rewrite it, to make it evidence.

## A ready-made attestation workflow

`.github/workflows/verifiable-attest.yml` in this repository is a reusable GitHub Actions workflow (`on: workflow_call`). It does what [Attestation for a release](#attestation-for-a-release) and [Sharing the cache between CI runners](#sharing-the-cache-between-ci-runners) describe, in one job:

1. installs the `Verifiable.Query` tool, then Z3 with `verifiable-query tools install` (the same pinned, checksummed download as `scripts/install-z3.sh`);
2. restores the proof cache from `actions/cache`, in `VERIFIABLE_CACHE_DIR`;
3. runs `verifiable-query attest <project> --out attestation/attestation.json`;
4. saves the cache, and uploads the attestation as a workflow artifact, also when attest fails.

```yaml
# .github/workflows/attest.yml in your repository
name: Attest
on:
  push:
    branches: [main]
jobs:
  attest:
    uses: ptetau/Verifiable.NET/.github/workflows/verifiable-attest.yml@main
    with:
      project: src/MyApp.Domain
    secrets:
      cache-key: ${{ secrets.VERIFIABLE_CACHE_KEY }}
```

| Input | Default | Meaning |
| --- | --- | --- |
| `project` | (required) | The project, `.sln`, `.slnf` or folder to attest, relative to the repository root. |
| `cache-key` | `verifiable-proofs` | Prefix of the `actions/cache` key. The workflow adds the commit SHA when it saves, and restores the newest entry with the prefix. Change it to start a fresh cache. |
| `rlimit` | `0` | Solver budget per proof, passed as `--rlimit`. `0` keeps the default. Raise it only for a proof that needs it. |
| `runs-on` | `ubuntu-latest` | The runner. Linux and macOS are supported by the Z3 install step. |
| `dotnet-version` | `10.0.x` | The SDK that runs the tool. |
| `tool-version` | latest | The `Verifiable.Query` version to install. Pin it so a new tool release does not change verdicts. |
| `artifact-name` | `verifiable-attestation` | Name of the uploaded artifact. |

The optional secret `cache-key` becomes `VERIFIABLE_CACHE_KEY` (at least 16 characters). Without it, signed cache entries do not survive the move to another runner and every run proves from scratch, which is correct but slower. Do not pass it to builds of untrusted pull requests. A workflow in a fork does not receive the secret.

The job fails when attest exits non-zero. Read the exit codes and findings under [Attestation for a release](#attestation-for-a-release). To attest several projects, call the workflow once per project with a different `artifact-name`.

This repository runs the same command on `Verifiable.Core` and on the sample projects that hold verified code, in the Linux `main` shard of `.github/workflows/ci.yml`, and uploads the files as the `verifiable-attestations-linux` artifact.

## The one-answer check in CI

The [one-answer check](spec-traceability.md#the-one-answer-check) is slow, so it is off by default. Turn it on for one CI build:

```bash
dotnet build -c Release -p:VerifiableRequireOneAnswer=true --no-incremental
```

Or run it as a report: `verifiable-query one-answer <project> --out report.json`.

## Reading results in a pipeline

| Need | How |
| --- | --- |
| JSON diagnostics, without parsing build logs | `verifiable-query check --project App.csproj --format json` (see the [CLI reference](../reference/cli.md#check)) |
| The full message of each build diagnostic, when MSBuild cuts it to one line | `dotnet build -p:VerifiableAgent=1 -p:ErrorLog=proof.sarif%2Cversion=2.1`, then read `runs[].results[].message.text` |
| A SARIF log turned into the `check` JSON | `verifiable-query check --sarif proof.sarif --format json` |
| Machine-readable blocks in build output | Set `VERIFIABLE_AGENT=1` (see the [agent guide](../agents.md)) |
| A stable exit code | `0` proved, `1` refuted, `2` undecided, `3` input error, `4` Z3 missing |

Other gates that fit a pipeline:

| Gate | Command |
| --- | --- |
| No unwritten bodies | `verifiable-query holes <project>` |
| Every spec clause covered | `verifiable-query clauses <project>` |
| No contract changed since sign-off | `verifiable-query lock <project> --check` |
| Stored data still fits the rules | `verifiable-query data ...` |

## The IDE

The analyzers also run in the IDE as you type. Proofs there can be slow on a large project.

```xml
<PropertyGroup>
  <VerifiableIdeLiveProving>cache-only</VerifiableIdeLiveProving>
</PropertyGroup>
```

With `cache-only`:

- IDE design-time builds (`DesignTimeBuild=true`) answer proof checks only from the memory and disk cache. They never start Z3 for a query that is not cached.
- A real build ignores the setting and always verifies completely.

So the IDE shows results for proofs your last build already ran, and the build stays the judge.

The package also ships code fixes for the IDE. See [Adopting step by step](scope-and-adoption.md#adopting-step-by-step-verifiablecandidate).
