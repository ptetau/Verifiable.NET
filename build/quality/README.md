# Quality gates

Each gate is one script in this folder. CI (`.github/workflows/quality.yml`) calls the same script, so a gate gives the
same answer locally and in CI. Run every gate except mutation with:

```bash
build/quality/all.sh --fast
```

Before each commit, `all.sh --staged` runs the fast set (formatting of staged C# files, Semgrep on uncommitted
changes) in seconds; `scripts/install-hooks.sh` makes git run it. For Claude Code, `.claude/settings.json` runs
`hook.sh` after every edit: it checks the formatting of the edited C# file (about 2 s) and sends any error back to the
agent. Without the .NET SDK on the PATH the hook does nothing.

Exit codes, the same on every gate: `0` passed, `1` the gate found a problem, `3` bad input, `4` a tool is missing (the
message says how to install it). Logs and reports go to `artifacts/quality/`.

| Gate | Script | Checks | Mode |
| --- | --- | --- | --- |
| guard | `guard.sh` | A PR that changes gate configuration has the label `quality-gate-change` | blocking |
| format | `format.sh` | Whitespace matches `.editorconfig` (`format.sh --fix` repairs it) | blocking |
| selftest | `selftest.sh` | Every gate fails on its canary in `canaries/` | blocking |
| vulnerable | `vulnerable.sh` | No NuGet package with a known vulnerability, direct or transitive | blocking |
| ratchet | `ratchet.sh` | Per analyzer rule, findings do not exceed `baseline.json` | advisory |
| complexity | `complexity.sh` | No method's estimated complexity got worse than the snapshot | advisory |
| codescore | `codescore.sh` | No method that the change touches is new or worse and over a limit on cognitive complexity, nesting, NPath or parameters; reports eight metrics for each touched method, before and after | advisory |
| semgrep | `semgrep.sh` | No new suppression, empty catch, tautological assert, `[Unverifiable]` or skipped test | advisory |
| devskim | `devskim.sh` | Security anti-patterns (SARIF to code scanning) | advisory |
| hotspots | `hotspots.sh` | Churn x size and co-change report | advisory, never blocks |
| codemap | `codemap.sh` | Map of all the code: each project, the worst files and the worst methods, ordered by structural debt x churn | advisory, never blocks |
| architecture | `tests/Verifiable.Architecture.Tests` | Assembly layering, kernel immutability, sealed analyzers, no namespace cycles | blocking (runs in ci.yml) |
| scaling | `scaling.sh` | The verifier's solver queries and Z3 work grow no faster with program size than `scaling-baseline.json` allows | advisory |
| mutation | `mutation.sh` | Mutation score of changed files in `Verifiable.Core` >= 75, counting a mutant the kernel's proof rejects as killed | advisory |
| readiness | `readiness.sh` | Every criterion in `docs/readiness.md` passed (`--run` measures first). Not on pull requests: `readiness.yml` runs it weekly, by hand and on a release tag | advisory |

## Analyzers and the ratchet

- Packs: the .NET SDK analyzers (`AnalysisLevel=latest-recommended`, code style enforced in the build), Meziantou.Analyzer,
  and SonarAnalyzer.CSharp. Sonar roughly doubles a clean build, so it runs only with `-p:QualityGate=true`
  (`ratchet.sh`, `all.sh` and CI set it). Measured clean build: 22 s before the packs, 26.5 s with SDK + Meziantou,
  40 s with Sonar as well.
- `rules.globalconfig` switches on rules beyond the defaults: S3776 (cognitive complexity over 15), S107 (more than 7
  parameters), S134 (nesting deeper than 3), S1067, S138, duplicate blocks (S4144, S1871, S1862), empty or swallowing
  catch blocks (S108, S2486). `tests/.editorconfig` turns off naming and layout rules that do not suit tests.
- In `src` and `tests` every warning is an error. Rules that had findings when the gates started are lowered to
  `suggestion` by the generated `ratchet.globalconfig`, so a new kind of finding fails the build at once, and an old kind
  can only shrink: `ratchet.sh` fails when any rule's count rises above `baseline.json`.
- Baseline when the gates started: 9,959 findings in 127 rules (S3776: 335 methods, S134: 152, S107: 58).
- After fixing findings, `ratchet.sh --update` lowers the counts and regenerates `ratchet.globalconfig` (a rule at 0 leaves
  it and becomes an error). Never fix findings in verdict code (`src/Verifiable.Core` and the code that decides "proved")
  without the rule in `docs/trusted-core.md`.
- NuGet audit runs on restore, direct and transitive. Its warnings are not errors, so a new advisory cannot break a release
  build; `vulnerable.sh` blocks PRs instead.

## Semgrep anti-gaming rules

Rules and their tests are in `semgrep/` (`semgrep --test build/quality/semgrep`). By default `semgrep.sh` reports only
findings that are new since the merge base with `main`, so the 67 findings that existed when the gate started (most in
analyzer code that runs `Process` and file-system calls) do not fail it; `semgrep.sh --all` lists them. Text inside C#
string literals is never reported by the anti-gaming rules, so test fixtures that hold `#pragma warning disable VER102` are fine. The break-it
corpus (`tests/Verifiable.Analyzers.Tests/Soundness/Corpus/`) is data and is not scanned (`.semgrepignore`).
Known gap: Semgrep 1.188 cannot parse 12 analyzer test files that use the newest C# syntax, and skips them.

## Security gates

- `devskim.sh` runs DevSkim 1.0.103 (pinned in `.config/dotnet-tools.json`) on `src` and `samples`, with DevSkim's
  `// DevSkim: ignore` comments disabled. It fails on an error-level finding that is not in `devskim-allowed.json`, the
  reviewed list of 12 false positives that existed when the gate started (2^128 in the SMT lowering, the SHA-256 digests
  that pin Z3, `System.Random` named in a list of banned APIs). Entries match on rule, file and matched text, not line.
  DevSkim reports provider token formats and weak crypto, not generic passwords; the Semgrep rules
  `hardcoded-credential` and `hardcoded-connection-string-password` cover those (in `src` and `samples`; tests hold fake
  keys on purpose). GitHub secret scanning with push protection is the backstop for real provider tokens (#291).
- `vulnerable.sh` lists vulnerable packages, direct and transitive, and fails on any.

## Hotspots

`hotspots.sh` runs Code Maat 1.0.4 (downloaded to `.tools/code-maat/`, SHA-256 checked) over the history of `src`,
`tests` and `samples`, and ranks C# files by commits x lines. It also lists files that change together. It never fails:
without Java, full history or the jar it prints a warning and exits 0. When it started, the top hotspot was
`CfgSsaLowerer.cs` (85 commits, 6,886 lines), about ten times the next file.

## Mutation

`mutation.sh` runs Stryker.NET 5.2.0 on `Verifiable.Core` with `Verifiable.Core.Tests`, mutating only the Core files
changed since the merge base. It exits at once when no Core file changed. Thresholds: high 90, low 80, break 75.

Stryker compiles mutants without the Verifiable analyzer, so it cannot see the Z3 proofs that check the kernel on
every build. `proofkill.py` closes that gap: it applies each mutant that no test caught to a scratch copy of
`src/Verifiable.Core` (`src/.proofkill-core`, removed afterwards) and builds it. That build proves the kernel with
`Verifiable.Analyzers.Bootstrap`, the frozen kernel, so a mutant cannot weaken its own check. A failed proof check
(`VER102`, `VER105`, `VER410`, ...) kills the mutant; an undecided proof (`VER103`, `VER106`) or a passing build does
not; a mutant that does not compile is left out. The score is (killed by a test + killed by a proof) / (mutants that
compile), and the summary shows both kinds apart (`mutation_score.py`).

Not mutated, because neither is in the shipped code: `Proofs/` (lemmas, compiled out of the analyzer) and the
arguments of `Spec.*` calls (stripped from IL). Whether a contract is strong enough is checked by the one-answer check
(`VER410`) and the break tests in `KernelSelfVerificationTests`, not here.

History: when the gate started, Stryker scored 23% (1,325 mutants, 780 not covered by any Core test). Every mutant
that survived was inside a `Spec.*` contract or in `Proofs/`. With those left out, a full run makes 207 mutants of
shipped kernel code and the Core tests kill all 207 (100%, 70 s). In a sample of 99 contract mutants, the proof
rejected 63. So today `proofkill.py` usually has nothing to re-prove; it is there so that a future change whose mutants
the tests miss but the proofs catch is not reported as untested.

The self-test canary (`canaries/mutation/`) is a small library whose only test checks one branch; it must score below
75.

- In a git worktree Stryker cannot match changed files and tests nothing; CI uses a normal clone. The script warns when
  Stryker computes no score.

## Complexity

- `complexity.sh` snapshots each `src/` project with a changed C# file, at the merge base and at HEAD, using
  ComplexityAnalysis.Tool 1.0.2, and fails when (a) a method's Big-O estimate provably got worse, or (b) a method that
  was already above cognitive complexity 15 got more complex. (b) closes a gap in the S3776 count ratchet, where one
  long method can grow while the count stays the same. No snapshot is committed: the baseline comes from the merge base.
- Big-O was known for only about 3% of methods when the gate started (all O(1)); the tool returns Unknown for
  Roslyn and immutable-collection calls, so (a) rarely fires here. `scaling.sh` measures growth instead (below). Cognitive complexity is known for every method.
- In gate builds, ComplexityAnalysis.Analyzers 1.6.2 reports costly work inside loops (BIG1001-BIG1005) and methods
  worse than O(n^2) (BIG1006). The ratchet counts them; there were none when the gate started.
- For agents: `build/quality/complexity.sh --rank src/<Project>/<Project>.csproj` lists the 20 most complex methods,
  worst first. `.mcp.json` registers the read-only `complexity-mcp` server (run `dotnet tool restore` first); its
  `analyze_project`, `query_member_evidence` and `compare_snapshots` tools return snapshots and evidence.

## Codescore

`codescore.sh` scores methods on the structural metrics of the BAML `codequality` command: cognitive complexity,
cyclomatic complexity, NPath, nesting, exits, lines, parameters and fan-out (`codescore-metrics.md` gives the rules).
The scorer is a small C# program in `build/quality/codescore/` that reads the code with Roslyn, the parser of the
compiler. `lib.sh` builds it the first time, and again when its source changes.

- **It reads only what the change touches.** Git gives the changed files and the changed lines. The gate parses each
  changed file as it is now and as it was at the merge base, and scores only the methods that hold a changed line. A
  method pairs with its earlier version by name and parameter types, also when its file was renamed, when it moved to
  a different file, or when its parameter list changed. A change to one line of the largest file in `src/` takes
  about 0.4 seconds; `codescore_test.py` fails above 1 second.
- **It fails** when a touched method is over a limit (`cognitive>15`, `nesting>4`, `npath>200`, `params>7`) and is new,
  or got worse in that metric. A method that was already over a limit and did not get worse never fails. Cyclomatic
  complexity, exits, lines and fan-out are reported and have no limit. A changed file with a syntax error exits 3: the
  gate does not score code that the compiler cannot read.
- **How we know the numbers are right.** `codescore.sh --conform` checks 250 values worked out by hand, one example
  for each metric rule (`canaries/codescore/fixtures/`). `codescore.sh --test` runs 14 cases on small Git
  repositories: which methods count as touched, and which earlier version each pairs with. On the 235 methods where
  Sonar rule S3776 reports a value, cognitive complexity is the same on 225. The other 10 each hold a `foreach` that
  deconstructs its item, which Sonar does not count. A first version used the tree-sitter parser from Python. It was
  replaced because tree-sitter read some C# patterns wrongly and reported no error (17 of 10,408 methods differed
  from Roslyn).
- It overlaps two older checks on purpose. The ratchet counts S3776, S134 and S107 findings for each project, and
  `complexity.sh` fails when a method above cognitive complexity 15 grows. Codescore adds NPath, shows the numbers
  for each method, and gives its answer without a build of the product.
- The gate also scores its own source: the default scope is `src` and `build/quality/codescore`.
- For agents: `build/quality/codescore.sh --rank src/Verifiable.Query` lists the 20 worst methods under a path. The
  metrics show code to read again. Do not split a method only to lower a number.

## Codemap

`codemap.sh [--top N] [path ...]` scores every method under `src`, `tests` and `samples` (about 7,400 methods in
3 seconds) and writes `artifacts/quality/codemap.md` and `codemap.json`. Use it to choose what to repair first.

- **Debt** of a method is how far it is over the four limits: the sum of `value / limit - 1` for each limit it
  breaks (NPath by logarithm, so one huge path count does not hide all else). The debt of a file is the sum for its
  methods.
- **Priority** is debt x (1 + the commits that touched the file in the last year). Complex code that nobody changes
  costs little; complex code that changes each week costs much.
- The report has three tables: each project (methods, methods over a limit, debt), the hotspot files, and the hotspot
  methods with each metric, fan-in and location. The JSON file holds every method.
- Fan-in is an estimate by name (`codescore-metrics.md`). The break-it corpus of the analyzer tests is left out.
- It is a report and never fails. CI uploads it as the artifact `quality-codemap`.

## Scaling

`scaling.sh` measures the whole verifier instead of guessing each method's Big-O. For four shapes (many methods, one
long method, many branches in a row, a chain of calls) `scaling.py` generates programs of size 8, 16 and 32, checks
them with `verifiable-query check --stats --profile` and an empty proof cache, and fits the growth exponent k
(cost ~ size^k) of the number of solver queries and of the total Z3 work (`rlimitCount`). Both are deterministic for
a pinned Z3; wall time is shown but never gated. It fails when k exceeds its limit in `scaling-baseline.json` (the
value measured when the limit was set, at least 1, plus 0.35), or when a generated program is not proved. The canary
is a generator whose program grows with n squared (k = 2).

Measured when the gate started: methods and long methods grow linearly. Branches in a row cost Z3 work with
k = 1.9 (each branch doubles the paths the solver reasons about). A chain of calls makes k = 1.36 queries at these sizes
because a caller's check also covers callees a few levels down; above about 30 calls it becomes linear.

## Rules for agents

- Fix the code, not the gate. Do not raise a count in `baseline.json`, lower a severity in `.editorconfig`, edit a canary,
  or add a suppression. Those files are gate configuration: a PR that changes them fails `guard` until a maintainer adds
  the label `quality-gate-change`.
- Lowering a count in `baseline.json` after you fix findings is welcome; it is still a gate-configuration change.
- Never silence a Verifiable rule (`VER*`); `VER107` makes that an error. Use `[Unverifiable]` only where AGENTS.md says.

## Promoting a gate from advisory to blocking

After a gate has run for one week with no false failure, remove `continue-on-error: true` from its job in
`.github/workflows/quality.yml`, and move its row above to "blocking", in one PR with the label.

## Base numbers (measured 2026-12-06, before the gates)

Linux container, 4 cores, .NET SDK 11.0.100, Z3 5.3.3 (`scripts/install-z3.sh`).

| Step | Time |
| --- | --- |
| `dotnet restore Verifiable.NET.sln` (warm cache) | 10 s |
| `dotnet build Verifiable.NET.sln -c Release -m:1` (clean, includes the Z3 proof of the kernel) | 77 s |
| `dotnet format whitespace` over the repository | 10 s |
| Test `Verifiable.Core.Tests` (45 tests) | 2 s |
| Test `Verifiable.CodeFixes.Tests` (26) | 16 s |
| Test `Verifiable.Generators.Tests` (69) | 10 s |
| Test `Verifiable.Query.Tests` (282) | 73 s |
| Test `Verifiable.Samples.Tests` (27) | 4 s |
| Test `Verifiable.Analyzers.Tests` | over 30 min in CI (sharded); not part of any gate |

The build had 0 warnings and 0 errors.
