# Quality gates

Each gate is one script in this folder. CI (`.github/workflows/quality.yml`) calls the same script, so a gate gives the
same answer locally and in CI. Run every gate except mutation with:

```bash
build/quality/all.sh --fast
```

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
| semgrep | `semgrep.sh` | No new suppression, empty catch, tautological assert, `[Unverifiable]` or skipped test | advisory |
| devskim | `devskim.sh` | Security anti-patterns (SARIF to code scanning) | advisory |
| hotspots | `hotspots.sh` | Churn x size and co-change report | advisory, never blocks |
| mutation | `mutation.sh` | Stryker mutation score of changed files in `Verifiable.Core` >= 75 | advisory |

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
