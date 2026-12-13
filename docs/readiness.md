# Readiness

**Status: not ready.** Verifiable.NET is a 0.x preview. This page sets the bar that it must meet before we call it ready.
`build/quality/readiness.sh` checks the bar. The bar is met only when that script exits `0`.

```bash
build/quality/readiness.sh          # check the facts in the repository and the reports already measured
build/quality/readiness.sh --run    # measure first (needs the .NET SDK and Z3; about an hour), then check
```

The `Readiness` workflow (`.github/workflows/readiness.yml`) runs `--run` each week, on each release tag, and by hand.
It does not run on pull requests, because it fails until the bar is met.

## Who it must be ready for

Regulated teams come first: teams that must show an auditor why they trust their code. For these teams, a result is
only as good as the evidence behind it. Thus, each criterion below is a measurement that can fail, and each measurement
keeps its report.

## What Verifiable.NET accepts

Verifiable.NET accepts a functional subset of C#. It refuses code outside the subset (`VER101`, `VER006`). The usual way
to adopt it is to move code into the subset with the bundled code fixes (`Verifiable.CodeFixes`, or
`verifiable-query fix`). Thus, the refusal measure counts the methods that are accepted **after** the code fixes, not
the methods that are accepted as they were written.

## The release promise

Ready means a 0.x preview: contracts can change between minor versions, so users pin their version. A preview and a
regulated audience pull in different directions, because regulated teams usually want a stable API. A 0.x release
gives these teams the evidence (the corpus, the mutation scores and an attestation), but not a promise of stability.

## The bar

| Criterion | Area | Target | How it is measured |
| --- | --- | --- | --- |
| `corpus-run` | Soundness | 0 failures | `SoundnessCorpusTests` runs every program in the break-it corpus, with witnesses and the run-time cross-check |
| `corpus-size` | Soundness | at least 880 rejected and 347 proved programs, 0 `@known-bug` | Counts the `@expect` lines in `tests/Verifiable.Analyzers.Tests/Soundness/Corpus` |
| `mutation-core` | Soundness | 100% of mutants killed | `mutation.sh --full` on all of `src/Verifiable.Core` (a test or the kernel's proof kills each mutant) |
| `mutation-translator` | Soundness | at least 85% killed | Mutation of the C# to SMT translation in `src/Verifiable.Analyzers/Smt` |
| `refusals` | Refusals | at least 90% of methods accepted, on at least 3 outside projects | Outside C# projects, after the bundled code fixes |
| `build-cost` | Build cost | at most 1.5 times a plain build | Median of 3 clean builds of `Verifiable.Samples.slnf`, analyzers on, against analyzers off |
| `agent-bench` | Usability | at least 80% of at least 50 tasks proved within 5 tries | A coding agent writes each task's C# and contracts, and loops on the build output |
| `debt` | Code debt | 0 findings | The total of `build/quality/baseline.json` |
| `release` | Release | version 0.x, and the README links this page | `Directory.Build.props` and `README.md` |
| `evidence` | Audience | exit 0 | `verifiable-query attest Verifiable.Samples.slnf` |

The targets are in `build/quality/readiness.json`. That file is gate configuration: a change to it needs the label
`quality-gate-change`.

## Where each criterion stands (13 December 2026)

| Criterion | State |
| --- | --- |
| `corpus-size` | Passes: 880 rejected, 347 proved, 0 known bugs. |
| `release` | Passes after this page is linked from the README. |
| `debt` | Fails: 9,925 findings in 127 rules. Five rules hold 5,590 of them (`MA0006`, `MA0001`, `MA0003`, `MA0076`, `CA1305`). |
| `corpus-run`, `mutation-core`, `build-cost`, `evidence` | Not measured yet. A tool exists, and `--run` measures them. |
| `mutation-translator`, `refusals`, `agent-bench` | Not measured. No tool exists yet. The plan is in [internal/readiness-plan.md](internal/readiness-plan.md). |

## What the bar leaves out

These choices make the bar weaker, and a regulated reader can ask about them:

- **No outside audit.** The soundness evidence is the corpus and mutation testing. This project wrote both, so
  they can share a blind spot.
- **No human trial.** Usability is measured with an agent benchmark only. It says nothing about how long a person takes
  to move code into the subset.
- **Build time is wall-clock time.** It is noisy. The `scaling` gate measures how the solver's work grows, and that
  measure is exact.
- **The plain build turns off every analyzer** (`-p:RunAnalyzers=false`), not only the proofs. Thus, the ratio is a
  little higher than the cost of the proofs alone.

## Report formats

`readiness.sh` reads each report from `artifacts/quality/readiness/`. A missing report makes its criterion "not
measured", and the gate fails. A tool that measures a criterion writes this report:

| Report | Criterion | Format |
| --- | --- | --- |
| `corpus.trx` | `corpus-run` | The TRX file of `dotnet test` (`Counters` element) |
| `mutation-core.md` | `mutation-core` | The `score.md` that `mutation.sh` writes |
| `mutation-translator.json` | `mutation-translator` | `{"score": 87.5}` (percent) |
| `refusals.json` | `refusals` | `{"projects": [{"name": "...", "methods": 120, "accepted": 111}]}` |
| `build-cost.json` | `build-cost` | `{"plain_s": [...], "verified_s": [...], "ratio": 1.42}` |
| `agent-bench.json` | `agent-bench` | `{"tasks": 50, "passed": 41, "max_tries": 5}` |
| `attest.exit` | `evidence` | The exit code of `verifiable-query attest` |

The gate writes `result.json` (`{"ready": false, "criteria": [...]}`) and `result.md` next to the reports.

## How the bar was chosen

The bar comes from a quiz on 13 December 2026:

| Question | Answer |
| --- | --- |
| Who must it be ready for first? | Regulated teams |
| What evidence proves that it does not report a false proved result? | The corpus and mutation testing |
| How much real C# must it accept? | 90%, counted after the bundled code fixes |
| How much slower can a verified build be? | At most 1.5 times |
| How do we prove that the tool works for its users? | An agent benchmark |
| What release promise comes with ready? | A 0.x preview |
| What must happen to the analyzer findings? | Zero findings |
| What do we build? | A gate in CI, this page and a plan of work |
