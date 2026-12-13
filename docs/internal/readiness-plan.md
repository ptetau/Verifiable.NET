# Plan: reach the readiness bar

This plan orders the work that makes `build/quality/readiness.sh` exit `0`. The bar is in
[docs/readiness.md](../readiness.md). Each step ends when its criterion has a report and the gate shows the result.

| Step | Criterion | Depends on | Size |
| --- | --- | --- | --- |
| 1. Take the first measurements | `corpus-run`, `mutation-core`, `build-cost`, `evidence` | none | hours |
| 2. Measure the translator with mutants | `mutation-translator` | none | days |
| 3. Measure refusals on outside code | `refusals` | none | days |
| 4. Build the agent benchmark | `agent-bench` | none | 1 to 2 weeks |
| 5. Remove the analyzer findings | `debt` | none | weeks |
| 6. Fix what the measurements find | any | 1 to 5 | unknown until measured |
| 7. Tag the release | all | 6 | hours |

Steps 1 to 5 do not depend on each other, so they can run at the same time.

## 1. Take the first measurements

1. Run the `Readiness` workflow by hand (`workflow_dispatch`).
2. Read the job summary. It gives the table of criteria and the measured value of each.
3. Record the results in the state table of `docs/readiness.md`.

Done when `corpus-run`, `mutation-core`, `build-cost` and `evidence` show "pass" or "fail", not "not measured".

## 2. Measure the translator with mutants

The C# to SMT translation (`src/Verifiable.Analyzers/Smt`) is trusted, not proved (`docs/trusted-core.md`). A wrong
translation can report a false proved result. Today no mutation run covers it.

1. Add a Stryker configuration for `src/Verifiable.Analyzers`, with `--mutate` set to `Smt/**`.
2. Use the corpus as the test suite. A mutant is killed when a corpus program changes its verdict.
3. Write the score to `artifacts/quality/readiness/mutation-translator.json`, and run the step from `readiness.sh --run`.

Risk: the corpus runs for many minutes, and Stryker runs it once for each mutant. Usually, the fix is to run only the
corpus programs that reach the mutated file (Stryker's coverage analysis), or to sample the mutants.

## 3. Measure refusals on outside code

1. Choose 3 open-source C# libraries with an MIT or Apache licence. Choose a parser, a numeric library and a domain
   library. Pin each to a commit.
2. Write `build/quality/refusals.py`. For each library, it adds `[assembly: VerifiableCandidate]`, applies
   `verifiable-query fix` until no fix applies, and then counts the methods with no `VER` error.
3. Write `refusals.json`, and run the step from `readiness.sh --run`.

Risk: "accepted" needs an exact definition. The proposal is a method that passes `verifiable-query check --target` after
it is promoted to `[Verifiable]`. A method that the fixes moved to the shell with `[Unverifiable]` counts as refused.

## 4. Build the agent benchmark

1. Write 50 tasks in `tests/AgentBench/`. Each task is a method signature, a plain-English rule and a hidden test.
   Take the rules from the samples and the corpus, so each task has a known answer.
2. Write a runner. It gives each task to a coding agent with `VERIFIABLE_AGENT=1`. The agent has 5 builds to reach a
   build with no errors, and then the hidden test must pass.
3. Write `agent-bench.json`, and run the benchmark from the `Readiness` workflow.

Decisions for this step:

- The model and the agent harness. Pin both, because the result changes with the model.
- The API key. The workflow needs a repository secret, so a maintainer must add it.
- The cost. One run is 50 tasks with up to 5 builds each.

## 5. Remove the analyzer findings

`build/quality/baseline.json` has 9,925 findings in 127 rules. Five rules hold 5,590 of them:

| Rule | Findings | Usual fix |
| --- | --- | --- |
| `MA0006` | 2,164 | Use `string.Equals` with a `StringComparison` |
| `MA0001` | 1,092 | Give `StringComparison` to string methods |
| `MA0003` | 1,024 | Name the boolean arguments |
| `MA0076` | 757 | Give a culture to string interpolation |
| `CA1305` | 553 | Give an `IFormatProvider` |

1. Fix one rule at a time, largest first. Most of these fixes are mechanical.
2. After each rule, run `ratchet.sh --update`. A rule at 0 becomes an error, so it cannot come back.
3. Do not fix findings in verdict code (`src/Verifiable.Core` and the code that decides "proved") without the rule in
   `docs/trusted-core.md`.

Each `ratchet.sh --update` changes gate configuration, so each pull request needs the label `quality-gate-change`.

## 6. Fix what the measurements find

Each failed criterion becomes work: a corpus failure is a soundness bug, a surviving mutant needs a test, and a slow
build needs a profile. The size of this step is unknown until steps 1 to 5 give numbers.

## 7. Tag the release

When `readiness.sh --run` exits `0` on `main`, change the status line of `docs/readiness.md` to "ready", and push a
release tag. The tag runs the `Readiness` workflow again, so the release keeps its evidence.
