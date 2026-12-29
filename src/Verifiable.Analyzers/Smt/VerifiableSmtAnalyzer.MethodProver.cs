using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Core;
using Verifiable.Shared;

namespace Verifiable.Analyzers.Smt;

public sealed partial class VerifiableSmtAnalyzer
{
    /// <summary>
    /// What one method's proof needs besides the build options: the block context, the method, the source file, and
    /// whether non-default immutable arrays are assumed in that file.
    /// </summary>
    private readonly record struct ProofTarget(
        OperationBlockAnalysisContext OpCtx,
        IMethodSymbol Method,
        string? SourceFilePath,
        bool NonDefaultImmArr);

    /// <summary>What the obligation loop saw, for the vacuity check that follows it.</summary>
    private sealed class ObligationRun
    {
        private readonly HashSet<(int Start, int Length, string Kind, string Contract)> _reportedFailures = [];

        public int LongestRefutedPreamble { get; private set; } = -1;

        public bool HadCacheMiss { get; set; }

        /// <summary>The solver is missing: the loop stopped, and nothing after it (the vacuity check) runs.</summary>
        public bool SolverMissing { get; set; }

        /// <summary>
        /// Notes a refuted obligation; true when it is the first refuted at its location with its kind and contract,
        /// so it is the one to report.
        /// </summary>
        public bool NoteRefuted(ProofObligation ob)
        {
            if (!ob.OfStaticInitialization)
            {
                // A goal of a type's static initialization was lowered on its own: its premises are not this method's.
                LongestRefutedPreamble = Math.Max(LongestRefutedPreamble, ob.ScriptPreamble.Length);
            }

            var dedupKey = (ob.Location.SourceSpan.Start, ob.Location.SourceSpan.Length, ob.Kind, ob.ContractText);
            return _reportedFailures.Add(dedupKey);
        }
    }

    /// <summary>
    /// Proves the methods of one compilation. One instance is made per compilation, so what it remembers (the solver-missing
    /// error is reported once) is per compilation, never shared with another compilation or another thread's.
    /// </summary>
    private sealed class MethodProver(SmtBuildOptions options, TypeRuleChecks typeChecks)
    {
        private int _reportedUnavailable;

        /// <summary>Proves one method (or one field or property initializer) of the compilation.</summary>
        public void Analyze(OperationBlockAnalysisContext opCtx)
        {
            opCtx.CancellationToken.ThrowIfCancellationRequested();
            Z3SolverRunner.SetMemoryBudget(options.ObligationMemoryMb);

            // An instance field or property initializer runs as part of construction, so it is checked like a
            // constructor body: in the primary constructor, whose parameters it may read, or another one (#108).
            // A static one runs as part of the type's static constructor, so it is checked there (#116).
            var initializer = opCtx.OwningSymbol is IFieldSymbol or IPropertySymbol;
            if (SelectMethod(opCtx, initializer) is not { } method) return;

            ReportMethodChecks(opCtx, method, initializer);

            var sourceTree = opCtx.OperationBlocks.FirstOrDefault()?.Syntax.SyntaxTree;
            var target = new ProofTarget(opCtx, method, sourceTree?.FilePath, NonDefaultImmutableArrays(opCtx, sourceTree));

            // A body with a Spec.Hole is not written yet, so there is nothing to prove: no obligation is checked and
            // nothing is reported proved. VER408 (HoleAnalyzer) fails the build for it. Its contract is still checked
            // for being possible to meet, before anyone tries to fill the hole (#79).
            if (HoleCatalog.ContainsHole(opCtx.OperationBlocks))
            {
                CheckEntryOnly(opCtx, method, options, target.NonDefaultImmArr, target.SourceFilePath, typeChecks);
                return;
            }

            ProveBody(target);
        }

        /// <summary>The method to prove for this block, or null when it is not one this build proves.</summary>
        private IMethodSymbol? SelectMethod(OperationBlockAnalysisContext opCtx, bool initializer)
        {
            if ((initializer ? InitializingConstructor(opCtx) : opCtx.OwningSymbol) is not IMethodSymbol method) return null;
            if (initializer &&
                (VerifiableSymbolHelpers.IsExemptGeneratedCode(opCtx.OwningSymbol) ||
                 !VerifiableSymbolHelpers.IsProved(opCtx.OwningSymbol)))
            {
                return null;
            }

            if (!initializer && VerifiableSymbolHelpers.IsSynthesizedRecordMember(method) ||
                VerifiableSymbolHelpers.IsExemptGeneratedCode(method) ||
                VerifiableSymbolHelpers.HasAttribute(method, VerifiableSymbolHelpers.PureAxiomAttr) ||
                VerifiableSymbolHelpers.TryGetGeneratedRegexAttribute(method, out _, out _))
            {
                return null;
            }

            if (!InvariantViewCheck.ProvedByThisBuild(method, opCtx.Compilation.Assembly))
            {
                return null;
            }

            if (options.Scope is not null && !InScope(method, options.Scope))
            {
                return null;
            }

            return method;
        }

        /// <summary>The checks of the method as written, before its body is lowered.</summary>
        private void ReportMethodChecks(OperationBlockAnalysisContext opCtx, IMethodSymbol method, bool initializer)
        {
            if (initializer) return;

            MisplacedPreconditions.Report(opCtx, method);
            if (options.RequireOneAnswer && OneAnswerCheck.IsCandidate(method))
            {
                ReportOneAnswer(opCtx, method, options);
            }

            if ((method.IsOverride || method.ContainingType?.AllInterfaces.Length > 0) &&
                CfgSsaLowerer.FindContractedOverriddenMethod(opCtx.Compilation, method) is { } contractedBase)
            {
                opCtx.ReportDiagnostic(OverrideOfContractedMethodError(method, contractedBase));
            }

            ReportInterfaceChecks(opCtx, method);
        }

        /// <summary>What a method that implements a member of a checked interface may not do (decision 0019).</summary>
        private void ReportInterfaceChecks(OperationBlockAnalysisContext opCtx, IMethodSymbol method)
        {
            if (CfgSsaLowerer.FindMethodNarrowedByRequires(opCtx.Compilation, method) is { } narrowed)
            {
                opCtx.ReportDiagnostic(NarrowedInterfaceMethodError(method, narrowed));
            }

            if ((options.ClosedEnums || NonDefaultImmutableArrays(opCtx, opCtx.OperationBlocks.FirstOrDefault()?.Syntax.SyntaxTree)) &&
                CfgSsaLowerer.FindMethodOfAnotherProject(opCtx.Compilation, method) is { } elsewhere)
            {
                opCtx.ReportDiagnostic(InterfaceOfAnotherProjectError(method, elsewhere));
            }
        }

        /// <summary>The project's non-default-array setting, unless this source file's own setting overrides it.</summary>
        private bool NonDefaultImmutableArrays(OperationBlockAnalysisContext opCtx, SyntaxTree? sourceTree)
        {
            var nonDefaultImmArr = options.NonDefaultImmutableArrays;
            if (sourceTree is not null &&
                opCtx.Options.AnalyzerConfigOptionsProvider.GetOptions(sourceTree)
                    .TryGetValue("verifiable.non_default_immutable_arrays", out var treeNonDefault) &&
                !string.IsNullOrWhiteSpace(treeNonDefault))
            {
                nonDefaultImmArr = SmtBuildOptions.IsTrue(treeNonDefault);
            }

            return nonDefaultImmArr;
        }

        private VacuityCheck NewVacuityCheck(ProofTarget t) =>
            new(t.OpCtx, t.Method, options, t.NonDefaultImmArr, t.SourceFilePath, typeChecks);

        /// <summary>Lowers a method body, proves each obligation it yields, and reports what Z3 says.</summary>
        private void ProveBody(ProofTarget t)
        {
            var opCtx = t.OpCtx;
            var method = t.Method;

            // Every [Verifiable] method is lowered. Only what lowering finds decides whether it is checked.
            var lowerer = new CfgSsaLowerer(
                opCtx.Compilation,
                method,
                closedEnums: options.ClosedEnums,
                nonDefaultImmutableArrays: t.NonDefaultImmArr);

            var allObligations = new List<ProofObligation>();
            var allErrors = new List<(string Contract, Location Location, string Error)>();
            LowerBlocks(t, lowerer, allObligations, allErrors);

            // A method whose code cannot be translated was not checked, and that is an error whatever it holds (#250):
            // callers, here or in another assembly, are proved as if each call returns normally with a value of the
            // declared type, and a call can be reached in ways no search of the source finds (a compiler-added call
            // such as an interpolated string handler's Append, a framework callback, reflection). The third argument
            // decides nothing in the live kernel; it makes the frozen kernel of the bootstrap agree (CheckSelectionKernel).
            var loweringFailed = allErrors.Count > 0;
            var selection = CheckSelectionKernel.Select(allObligations.Count, loweringFailed, knownObligationSource: loweringFailed);
            if (selection == MethodCheck.NothingToProve)
            {
                // Nothing is proved, but preconditions no input can meet still mean the method can never be called (#79).
                NewVacuityCheck(t).CheckEntry(lowerer);
                return;
            }

            foreach (var err in allErrors)
            {
                opCtx.ReportDiagnostic(allObligations.Count == 0 && !HasContracts(opCtx.OperationBlocks)
                    ? UncheckedMethodError(method, err)
                    : UnsupportedContractError(method, err));
            }

            var run = ProveObligations(t, allObligations);
            if (run.SolverMissing) return;

            // Vacuity: if the premises themselves contradict, every goal above was "proved" without meaning
            // anything. Assertions only accumulate, so the longest preamble contains every premise of the method.
            // A refuted goal shows its own premises are satisfiable, which settles it only if it saw all of them.
            if (allObligations.Count > 0 && !run.HadCacheMiss)
            {
                CheckPremises(t, lowerer, allObligations, run.LongestRefutedPreamble);
            }
        }

        /// <summary>Lowers each lowered block of the method into <paramref name="allObligations"/> and <paramref name="allErrors"/>.</summary>
        private static void LowerBlocks(
            ProofTarget t,
            CfgSsaLowerer lowerer,
            List<ProofObligation> allObligations,
            List<(string Contract, Location Location, string Error)> allErrors)
        {
            var opCtx = t.OpCtx;
            var method = t.Method;
            foreach (var block in opCtx.OperationBlocks)
            {
                if (IsLoweredBlock(block))
                {
                    var cfg = opCtx.GetControlFlowGraph(block);
                    try
                    {
                        var outcome = lowerer.Lower(cfg, opCtx.OperationBlocks);
                        allObligations.AddRange(outcome.Obligations);
                        allErrors.AddRange(outcome.Errors);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // A bug in the translation must not turn into an analyzer crash that leaves the method
                        // unchecked behind a generic AD0001 warning. Treat it as untranslatable code instead.
                        allErrors.Add((
                            method.Name,
                            method.Locations.FirstOrDefault() ?? Location.None,
                            $"Internal error while translating this method ({ex.GetType().Name}: {OneLine(ex.Message)}). Please report it."));
                    }
                }
            }
        }

        /// <summary>Asks Z3 about each obligation in order and reports the ones that are refuted or undecided.</summary>
        private ObligationRun ProveObligations(ProofTarget t, List<ProofObligation> allObligations)
        {
            var run = new ObligationRun();

            foreach (var ob in allObligations)
            {
                t.OpCtx.CancellationToken.ThrowIfCancellationRequested();
                var result = SolveObligation(t, ob);
                if (result.CacheMiss)
                {
                    run.HadCacheMiss = true;
                    continue;
                }
                var verdict = ProofKernel.Decide(result.Status);

                if (verdict == ObligationVerdict.Proved)
                {
                    continue;
                }

                if (verdict == ObligationVerdict.SolverMissing)
                {
                    ReportSolverMissing(t, ob, verdict);
                    run.SolverMissing = true;
                    return run;
                }

                if (verdict == ObligationVerdict.Refuted)
                {
                    if (run.NoteRefuted(ob)) ReportRefuted(t, ob, result);
                }
                else
                {
                    // ObligationVerdict.Undecided: never silently treated as proved.
                    ReportUndecided(t, ob, result);
                }
            }

            return run;
        }

        /// <summary>Runs one obligation's query, with the call's context recorded for the solver's own diagnostics.</summary>
        private SmtQueryResult SolveObligation(ProofTarget t, ProofObligation ob)
        {
            var opCtx = t.OpCtx;
            var method = t.Method;
            var script = BuildQueryScript(ob);
            var satEvals = SmtCounterexampleAnalyzer.BuildSatEvalExprs(ob.ResultSmtTerm, ob.GoalClauses);
            var span = ob.Location.GetMappedLineSpan();
            var symbolName = method.ContainingType is { } ct ? $"{ct.Name}.{method.Name}" : method.Name;
            var prevContext = Z3SolverRunner.CurrentCallContext.Value;
            Z3SolverRunner.CurrentCallContext.Value = new SolverCallContext(
                symbolName,
                ob.Kind,
                OneLine(ob.ContractText),
                span.Path ?? t.SourceFilePath ?? string.Empty,
                span.StartLinePosition.Line + 1);
            try
            {
                return options.ObligationTimeoutMs is int customTimeout
                    ? Z3SolverRunner.Execute(script, options.Z3Path, t.SourceFilePath, timeoutMs: customTimeout, satEvalExprs: satEvals, rlimit: options.ObligationRlimit, cacheDirectory: options.CacheDir, cancellationToken: opCtx.CancellationToken, cacheOnly: options.CacheOnly)
                    : Z3SolverRunner.Execute(script, options.Z3Path, t.SourceFilePath, satEvalExprs: satEvals, rlimit: options.ObligationRlimit, cacheDirectory: options.CacheDir, cancellationToken: opCtx.CancellationToken, cacheOnly: options.CacheOnly);
            }
            finally
            {
                Z3SolverRunner.CurrentCallContext.Value = prevContext;
            }
        }

        /// <summary>Reports that Z3 is missing, once per compilation.</summary>
        private void ReportSolverMissing(ProofTarget t, ProofObligation ob, ObligationVerdict verdict)
        {
            if (Interlocked.Exchange(ref _reportedUnavailable, 1) != 0) return;

            var z3Loc = t.Method.Locations.FirstOrDefault() ?? ob.Location;
            var blocks = ProofKernel.BlocksBuild(verdict, options.AllowMissingSolver);
            var elmMissing = ElmDiagnosticFormatter.Format(
                "Z3 SOLVER NOT FOUND",
                z3Loc,
                blocks
                    ? "The Z3 SMT solver executable could not be found, so the proofs that need it were not checked. The build stops because unchecked code must not pass as verified."
                    : "The Z3 SMT solver executable could not be found, so compile-time proof checks were skipped (`VerifiableAllowMissingZ3` is set).",
                explanation: "Checked `VERIFIABLE_Z3_PATH`, `.tools/z3`, `~/.verifiable/z3`, and `PATH`.",
                fixHint: blocks
                    ? "Run `verifiable-query tools install z3`, install the `Verifiable.Z3` NuGet package (included with `Verifiable.NET`), pass `-p:VerifiableZ3Path=...`, set `VERIFIABLE_Z3_PATH`, or install `z3` on `PATH`. To build without proofs on purpose, set `<VerifiableAllowMissingZ3>true</VerifiableAllowMissingZ3>`."
                    : "Run `verifiable-query tools install z3`, install the `Verifiable.Z3` NuGet package (included with `Verifiable.NET`), pass `-p:VerifiableZ3Path=...`, set `VERIFIABLE_Z3_PATH`, or install `z3` on `PATH`.",
                summary: blocks
                    ? "Z3 not found, so proofs were not checked. Install Z3 (`verifiable-query tools install z3`, Verifiable.Z3 package, scripts/install-z3, VERIFIABLE_Z3_PATH or PATH), or set <VerifiableAllowMissingZ3>true</VerifiableAllowMissingZ3> to build without proofs."
                    : "Z3 not found; proof checks skipped because VerifiableAllowMissingZ3 is set.");
            // Reported once per compilation and without a source location, so a `#pragma` or per-file
            // setting in whichever file happened to reach Z3 first cannot switch off the whole check.
            t.OpCtx.ReportDiagnostic(Diagnostic.Create(
                VerifiableDescriptors.Z3SolverUnavailable,
                Location.None,
                blocks ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
                additionalLocations: null,
                properties: null,
                elmMissing));
        }

        /// <summary>Reports an obligation Z3 refuted (VER102), with its counterexample.</summary>
        private void ReportRefuted(ProofTarget t, ProofObligation ob, SmtQueryResult result)
        {
            var method = t.Method;
            var insight = SmtCounterexampleAnalyzer.Analyze(result.Model, ob.GoalClauses);
            var ceSummary = FormatCounterexampleSummary(ob, result.Model, insight.EvaluatedResult);
            var baseFixHint = GetFixHint(ob);
            var combinedFixHint = insight.BoundaryHint is not null
                ? $"{baseFixHint} {insight.BoundaryHint}"
                : baseFixHint;
            var agentPayload = options.IsAgentMode
                ? BuildAgentJsonBlock(method, ob, result, combinedFixHint)
                : null;
            var failSummary =
                $"{ob.Kind} of {method.ContainingType?.Name}.{method.Name} fails: " +
                OneLine(ob.Reason ?? ob.ContractText) + "; " + OneLine(ceSummary);
            var elmFail = ElmDiagnosticFormatter.Format(
                "PROOF FAILED",
                ob.Location,
                $"Z3 found inputs that break a {FormatKindLabel(ob.Kind)} in `{method.ContainingType?.Name}.{method.Name}`.",
                spirit: ob.Reason,
                contract: $"{ob.Kind}: {ob.ContractText}",
                counterexample: ceSummary,
                explanation: insight.FailedClauseBlock,
                fixHint: combinedFixHint,
                agentPayload: agentPayload,
                summary: failSummary,
                relatedLocation: ob.ContractLocation,
                relatedHeading: ob.ContractLocationLabel);

            var additionalLocs = ob.ContractLocation is { IsInSource: true } cl && cl != Location.None
                ? new[] { cl }
                : null;

            t.OpCtx.ReportDiagnostic(Diagnostic.Create(
                VerifiableDescriptors.ProofObligationFailed,
                ob.Location,
                additionalLocations: additionalLocs,
                properties: BuildAgentProperties(method, ob, combinedFixHint, BuildCounterexampleJson(ob, result)),
                elmFail));
        }

        /// <summary>Reports an obligation Z3 could not decide (VER103).</summary>
        private static void ReportUndecided(ProofTarget t, ProofObligation ob, SmtQueryResult result)
        {
            var method = t.Method;
            var undecidedHint = UndecidedFixHint(ob);
            var unknownSummary =
                $"Z3 returned {result.Status} for {method.ContainingType?.Name}.{method.Name}: {OneLine(ob.ContractText)}" +
                (string.IsNullOrWhiteSpace(result.ErrorMessage) ? string.Empty : $" — {OneLine(result.ErrorMessage!)}");
            var elmUnknown = ElmDiagnosticFormatter.Format(
                "SOLVER COULD NOT DECIDE",
                ob.Location,
                $"Z3 returned `{result.Status}` while checking `{ob.ContractText}` in `{method.ContainingType?.Name}.{method.Name}`.",
                spirit: ob.Reason,
                explanation: string.IsNullOrWhiteSpace(result.ErrorMessage) ? null : result.ErrorMessage,
                fixHint: undecidedHint,
                summary: unknownSummary,
                relatedLocation: ob.ContractLocation,
                relatedHeading: ob.ContractLocationLabel);
            t.OpCtx.ReportDiagnostic(Diagnostic.Create(
                VerifiableDescriptors.SmtSolverUnknown,
                ob.Location,
                additionalLocations: null,
                properties: BuildAgentProperties(
                    method,
                    ob,
                    "Fix: " + undecidedHint,
                    counterexampleJson: null),
                elmUnknown));
        }

        /// <summary>Checks that the assumptions behind a method's proofs can hold, at once and for each callee guarantee.</summary>
        private void CheckPremises(
            ProofTarget t,
            CfgSsaLowerer lowerer,
            List<ProofObligation> allObligations,
            int longestRefutedPreamble)
        {
            var vacuity = NewVacuityCheck(t);
            // The goals of a static initialization the method relies on (#350) were lowered on their own, with premises of
            // their own: the method's premises are those of its own goals.
            var own = allObligations.Where(o => !o.OfStaticInitialization).ToList();
            if (own.Count == 0)
            {
                vacuity.CheckEntry(lowerer);
                return;
            }

            var allPremises = own.OrderByDescending(o => o.ScriptPreamble.Length).First().ScriptPreamble;
            var (premises, premisesCacheMiss) = longestRefutedPreamble < allPremises.Length
                ? vacuity.RunCore(allPremises)
                : (SmtStatus.Sat, false);

            if (premisesCacheMiss) return;

            if (ProofKernel.PremisesContradict(premises))
            {
                // A parameter type with no valid value is reported once, at the type, not at every method using it.
                if (!vacuity.CoveredByTypeReport) vacuity.ReportContradictoryPremises();
            }
            else if (VacuityKernel.CheckUndecided(premises))
            {
                vacuity.Undecided.Add("whether the method's assumptions can all hold at once");
            }

            // Even when the premises hold as a whole (or Z3 could not decide that), a callee guarantee may
            // still be impossible on one path.
            if (VacuityKernel.ChecksEachGuarantee(premises))
            {
                vacuity.CheckCalleeGuarantees(lowerer, premises);
            }

            vacuity.ReportUndecided();
        }
    }
}
