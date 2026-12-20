# The break-it corpus

Small C# programs written to catch the analyzer out. `SoundnessCorpusTests` runs each one through the analyzers and through the CLR.

## How a program is checked

1. **Verdict.** The analyzers (gatekeeper, SMT, `VER007`, suppression audit, holes `VER408`, migrations `VER112`-`VER114`) run on the program, after the Verifiable generators (including `[ValueTable]`, `[EffectiveFrom]` and `[Effects]`). It counts as **rejected** if they report any `VER` error, or `VER106`. Compile errors, analyzer crashes and a missing Z3 fail the test outright. A `VER` error hidden by `#pragma warning disable`, `[SuppressMessage]` or `[UnconditionalSuppressMessage]` does not count for the verdict (the suppression audit, VER107, rejects such programs), but the method it was reported on counts as rejected for the cross-check, so a suppressed false proof is never reported as a soundness bug.
2. **Witness.** A rejected program must show it really is wrong. An `@witness` call is run with the contracts checked at run time (see `RuntimeSpec`). Its preconditions must hold, and it must break a postcondition, a callee's precondition, a loop invariant or `Decreases` measure, or throw. This keeps mistaken entries out of the corpus.
3. **Cross-check.** Every static method the analyzer accepted is run on about 300 GalaxyCheck inputs, biased towards edges (0, ±1, `MinValue`, `MaxValue`, empty strings, odd characters). If a run meets the preconditions but breaks a contract, the analyzer proved something false, and the test fails. A run that goes through a method the analyzer rejected is set aside, because proofs are modular: a caller is proved against its callees' contracts, not their code. Programs marked `@known-bug` skip this step.

## Crash isolation

The analyzers run in a long-lived child process (`dotnet Verifiable.Analyzers.Tests.dll --corpus-worker`, see `AnalysisWorkerClient`), not in the test host. A stack overflow, a hang (120 s limit) or runaway memory (6 GB working set) kills only that process: the program is reported as `Fatal` with its name, and the next program gets a fresh worker, so the other results of the run survive. On Linux the worker gets a 256 MB stack (`ulimit -s`), so deep but finite recursion in an analyzer succeeds instead of failing; macOS caps `ulimit -s` at 64 MB and Windows keeps the default stack, so such a program is reported as `Fatal` there. Each analysis costs a JSON round trip but no process start after the first.

At run time, postconditions see each parameter's value on entry, as the analyzer does. The program's own `[Conditional("VERIFIABLE_SPEC")]` attributes are dropped, so calls to `[Ghost]` lemmas run: a run that relies on a rejected lemma is set aside like any other run through a rejected method. Recursion deeper than 2,000 calls counts as broken (it may never return), so runaway recursion fails one test instead of crashing the test run.

## Directives

Comment lines of the form `// @name: value`:

| Directive | Meaning |
| --- | --- |
| `@expect: rejected` | The program is wrong; the analyzer must report an error. |
| `@expect: proved` | The program is right; the analyzer must accept it, and the cross-check must find nothing. |
| `@witness: Ns.Type.Method(args)` | A static call that shows the program is wrong. Repeatable. |
| `@no-witness: reason` | For bugs a run cannot show, such as a leaked `[MustConsume]` token. |
| `@known-bug: description` | The analyzer gets this wrong today. The test passes while that stays true and fails once it is fixed, so the marker is removed with the fix. |
| `@runtime: skip reason` | Skip the cross-check, for example when a loop is too slow to run. |
| `@library: Name checked\|unchecked [metadata\|source]` | A second assembly the program references, built before it. Repeatable. See "Two assemblies" below. |

## Two assemblies

Some bugs need a second assembly: the program trusts code that another build produced (#250, #305, #318). Name the library in a directive and put its code after a section line:

```csharp
// @expect: rejected
// @library: Third unchecked
// @witness: Corpus.CrossAssembly.TupleEquality.Same(new T.Fake(0), new T.Fake(0))
using T;
...program, as usual...

// ---- Third.cs ----
namespace T;
...the library's code...
```

- The text before the first `// ---- Name.cs ----` line is the program; each later section is the code of the library `Name`. Every `@library` needs its section and every section needs its `@library`. Directives are read from the program part only. Libraries do not reference each other.
- `unchecked` builds the library without Verifiable's generators, as an assembly of a project that does not use Verifiable is built: no `[TypeAlias]` members, no recorded contract metadata, so the program may trust nothing in it. `checked` builds it with them, as a Verifiable build (`AnalyzerTestHarness.CompileLibraryReference`), so the program may use what the build proved. Analyzers never run on a library; they run on the program only.
- `metadata` (the default) references the emitted assembly. `source` references the library's compilation, as an IDE references another project.
- The analysis (in the worker process) and the run-time half use the same library build. At run time both assemblies are loaded into one collectible load context, so a `@witness` and the cross-check call into the library for real. A witness argument can build library values: `new T.Fake(0)`, `default(T.Boom)`.
- The library's types are not cross-checked as inputs (the generators only make integers, `bool`, `char`, `string`, `decimal` and `Half`), so give such a program a witness.
- `crossassembly/` holds the #318 cases (`ConstrainedStructTrustTests` pins the same verdicts); `SoundnessCorpusTests.Judge` is the check, and `CorpusLibraryTests` shows that a wrong verdict for a two-assembly program fails it.

## Writing a program

- One idea per file, in a folder for its area. Start with a one-line comment saying why the program is wrong (or right).
- Put the code in a `[Verifiable]` static class with static methods, so the witness and the cross-check can call it.
- Make the bug real in C#, not just surprising: the witness must break a contract when it runs.
- `Spec.Ensures(Spec.Result<T>() ...)` (the bool form) is not checked at run time; use `Spec.Ensures<T>(r => ...)`. In `Spec.EnsuresWhen<T>(guard, r => ...)` the guard may mention `Spec.Result<T>()`: it is evaluated after the method returns. A guard that mentions the result with a bool-form postcondition is still not checked.
- A `@witness` is exactly one call. A `;` outside a string or char literal is rejected with an error (before this, only the first statement ran and the rest was silently ignored). Write one `@witness` line per call, or put the sequence in a static method of the program and witness that.
- Source generators: the Verifiable generators run on the corpus program, but the BCL `[GeneratedRegex]` generator does not, so a program using it cannot be tested here (the partial method has no body). Loading the SDK's generator assembly into the driver is possible but depends on the installed SDK, so it is left out for now.
- Methods with `ref`, `out` or `in` parameters, generic methods, and parameters other than integers, `bool`, `char`, `string`, `decimal` and `Half` (`double` and `float` are not generated) are not cross-checked. Give such programs a witness.
- Don't depend on anything that differs between machines: the corpus runs on Linux, Windows and macOS.
