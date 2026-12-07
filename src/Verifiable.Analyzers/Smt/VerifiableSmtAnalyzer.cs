using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Core;

namespace Verifiable.Analyzers.Smt;

// Reading VERIFIABLE_AGENT environment variable for deterministic agent diagnostics
#pragma warning disable RS1035

/// <summary>
/// Verifies <c>Spec.Requires</c>, <c>Spec.Ensures</c>, <c>[Invariant]</c>, <c>Spec.LoopInvariant</c>, <c>Spec.Decreases</c>,
/// <c>[TypeAlias&lt;T&gt;]</c>, and <c>[CheckedArithmetic]</c> contracts inside <c>[Verifiable]</c> methods using CFG-to-SSA lowering and out-of-process Z3.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class VerifiableSmtAnalyzer : DiagnosticAnalyzer
{
    private readonly IReadOnlyList<string>? _queryScope;

    /// <summary>The analyzer a build loads: it proves every <c>[Verifiable]</c> method, or only those the
    /// <c>VerifiableScope</c> build property names (which <see cref="ProofSuppressionAuditor"/> reports as VER107).</summary>
    public VerifiableSmtAnalyzer()
    {
    }

    /// <summary>
    /// For <c>verifiable-query check --target</c>/<c>--clause</c>: prove only the methods <paramref name="queryScope"/>
    /// names. The scope is passed here, not as a build property, because it narrows one query (whose output says so),
    /// not a build, so it is not reported as a weakened proof check. Null proves every method.
    /// </summary>
    internal VerifiableSmtAnalyzer(IReadOnlyList<string>? queryScope)
    {
        _queryScope = queryScope is { Count: > 0 } ? queryScope : null;
    }

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        [
            VerifiableDescriptors.InvalidContractExpression,
            VerifiableDescriptors.ProofObligationFailed,
            VerifiableDescriptors.SmtSolverUnknown,
            VerifiableDescriptors.Z3SolverUnavailable,
            VerifiableDescriptors.ContradictoryPremises,
            VerifiableDescriptors.VacuityCheckUndecided,
            VerifiableDescriptors.OpenContract,
            VerifiableDescriptors.OneAnswerInconclusive
        ];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        // Generated-looking files are analysed too (#84): only the Verifiable generators' own output is left out, by
        // VerifiableSymbolHelpers.IsVerifiableGeneratorOutput, so hand-written code cannot skip proof by a file name or header.
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(compilationCtx =>
        {
            var globalOptions = compilationCtx.Options.AnalyzerConfigOptionsProvider.GlobalOptions;
            globalOptions.TryGetValue("build_property.VerifiableZ3Path", out var msbuildZ3Path);
            globalOptions.TryGetValue("build_property.VerifiableAgent", out var msbuildAgent);
            globalOptions.TryGetValue("build_property.VerifiableClosedEnums", out var msbuildClosedEnums);
            globalOptions.TryGetValue("build_property.VerifiableNonDefaultImmutableArrays", out var msbuildNonDefaultImmArr);
            globalOptions.TryGetValue("build_property.VerifiableAllowMissingZ3", out var msbuildAllowMissingZ3);
            globalOptions.TryGetValue("build_property.VerifiableScope", out var msbuildScope);
            globalOptions.TryGetValue("build_property.VerifiableZ3TimeoutMs", out var msbuildTimeout);
            globalOptions.TryGetValue("build_property.VerifiableZ3Rlimit", out var msbuildRlimit);
            globalOptions.TryGetValue("build_property.VerifiableZ3MemoryMB", out var msbuildMemoryMb);
            globalOptions.TryGetValue("build_property.VerifiableCacheDir", out var msbuildCacheDir);
            globalOptions.TryGetValue("build_property.DesignTimeBuild", out var msbuildDesignTimeBuild);
            globalOptions.TryGetValue("build_property.VerifiableIdeLiveProving", out var msbuildIdeLiveProving);
            var isDesignTimeBuild =
                msbuildDesignTimeBuild == "1" || string.Equals(msbuildDesignTimeBuild, "true", StringComparison.OrdinalIgnoreCase);
            var cacheOnly = isDesignTimeBuild &&
                string.Equals(msbuildIdeLiveProving, "cache-only", StringComparison.OrdinalIgnoreCase);
            var scope = _queryScope ?? ParseScope(msbuildScope);
            var obligationTimeoutMs = int.TryParse(msbuildTimeout, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsedTimeout) &&
                                      parsedTimeout >= 1 && parsedTimeout <= 600_000
                ? parsedTimeout
                : (int?)null;
            var obligationRlimit = int.TryParse(msbuildRlimit, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsedRlimit) &&
                                   parsedRlimit >= 0
                ? parsedRlimit
                : (int?)null;
            var obligationMemoryMb = ParseMemoryMb(msbuildMemoryMb);
            globalOptions.TryGetValue("build_property.VerifiableRequireOneAnswer", out var msbuildRequireOneAnswer);
            var requireOneAnswer =
                msbuildRequireOneAnswer == "1" || string.Equals(msbuildRequireOneAnswer, "true", StringComparison.OrdinalIgnoreCase);

            var envAgent = Environment.GetEnvironmentVariable("VERIFIABLE_AGENT");
            var isAgentMode =
                envAgent == "1" || string.Equals(envAgent, "true", StringComparison.OrdinalIgnoreCase) ||
                msbuildAgent == "1" || string.Equals(msbuildAgent, "true", StringComparison.OrdinalIgnoreCase);

            var closedEnums =
                msbuildClosedEnums == "1" || string.Equals(msbuildClosedEnums, "true", StringComparison.OrdinalIgnoreCase);

            var globalNonDefaultImmArr =
                msbuildNonDefaultImmArr == "1" || string.Equals(msbuildNonDefaultImmArr, "true", StringComparison.OrdinalIgnoreCase);

            var allowMissingSolver =
                msbuildAllowMissingZ3 == "1" || string.Equals(msbuildAllowMissingZ3, "true", StringComparison.OrdinalIgnoreCase);

            var reportedUnavailable = 0;
            // The names that code in this compilation mentions, read once and only when a method is not checked.
            var mentionedNames = new Lazy<HashSet<string>>(
                () => MentionedNames(compilationCtx.Compilation, compilationCtx.CancellationToken),
                System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);
            var typeChecks = new TypeRuleChecks(compilationCtx.Compilation, scope, closedEnums, globalNonDefaultImmArr, msbuildZ3Path, msbuildCacheDir, cacheOnly);

            // A type whose own rules admit no value: every proof that assumes one passes for nothing (#79).
            compilationCtx.RegisterSymbolAction(
                symCtx =>
                {
                    Z3SolverRunner.MemoryBudgetMb = obligationMemoryMb;
                    typeChecks.Report(symCtx);
                },
                SymbolKind.NamedType);

            compilationCtx.RegisterOperationBlockAction(opCtx =>
            {
                opCtx.CancellationToken.ThrowIfCancellationRequested();
                Z3SolverRunner.MemoryBudgetMb = obligationMemoryMb;

                // An instance field or property initializer runs as part of construction, so it is checked like a
                // constructor body: in the primary constructor, whose parameters it may read, or another one (#108).
                // A static one runs as part of the type's static constructor, so it is checked there (#116).
                var initializer = opCtx.OwningSymbol is IFieldSymbol or IPropertySymbol;
                if ((initializer ? InitializingConstructor(opCtx) : opCtx.OwningSymbol) is not IMethodSymbol method) return;
                if (initializer &&
                    (VerifiableSymbolHelpers.IsExemptGeneratedCode(opCtx.OwningSymbol) ||
                     VerifiableSymbolHelpers.GetScope(opCtx.OwningSymbol) != VerificationScope.Verifiable))
                {
                    return;
                }

                if (!initializer && VerifiableSymbolHelpers.IsSynthesizedRecordMember(method) ||
                    VerifiableSymbolHelpers.IsExemptGeneratedCode(method) ||
                    VerifiableSymbolHelpers.HasAttribute(method, VerifiableSymbolHelpers.PureAxiomAttr) ||
                    VerifiableSymbolHelpers.TryGetGeneratedRegexAttribute(method, out _, out _))
                {
                    return;
                }

                if (VerifiableSymbolHelpers.GetScope(method) != VerificationScope.Verifiable)
                {
                    return;
                }

                if (scope is not null && !InScope(method, scope))
                {
                    return;
                }

                if (!initializer) MisplacedPreconditions.Report(opCtx, method);

                if (!initializer && requireOneAnswer && OneAnswerCheck.IsCandidate(method))
                {
                    ReportOneAnswer(opCtx, method, msbuildZ3Path, closedEnums, globalNonDefaultImmArr, msbuildCacheDir, cacheOnly);
                }

                if (!initializer && (method.IsOverride || method.ContainingType?.AllInterfaces.Length > 0) &&
                    CfgSsaLowerer.FindContractedOverriddenMethod(opCtx.Compilation, method) is { } contractedBase)
                {
                    opCtx.ReportDiagnostic(OverrideOfContractedMethodError(method, contractedBase));
                }

                var sourceTree = opCtx.OperationBlocks.FirstOrDefault()?.Syntax.SyntaxTree;
                var nonDefaultImmArr = globalNonDefaultImmArr;
                if (sourceTree is not null &&
                    opCtx.Options.AnalyzerConfigOptionsProvider.GetOptions(sourceTree)
                        .TryGetValue("verifiable.non_default_immutable_arrays", out var treeNonDefault) &&
                    !string.IsNullOrWhiteSpace(treeNonDefault))
                {
                    nonDefaultImmArr =
                        treeNonDefault == "1" || string.Equals(treeNonDefault, "true", StringComparison.OrdinalIgnoreCase);
                }

                // A body with a Spec.Hole is not written yet, so there is nothing to prove: no obligation is checked and
                // nothing is reported proved. VER408 (HoleAnalyzer) fails the build for it. Its contract is still checked
                // for being possible to meet, before anyone tries to fill the hole (#79).
                if (HoleCatalog.ContainsHole(opCtx.OperationBlocks))
                {
                    CheckEntryOnly(opCtx, method, closedEnums, nonDefaultImmArr, msbuildZ3Path, sourceTree?.FilePath, typeChecks, msbuildCacheDir, cacheOnly);
                    return;
                }

                // Every [Verifiable] method is lowered. Only what lowering finds decides whether it is checked.
                var lowerer = new CfgSsaLowerer(
                    opCtx.Compilation,
                    method,
                    closedEnums: closedEnums,
                    nonDefaultImmutableArrays: nonDefaultImmArr);

                var allObligations = new List<ProofObligation>();
                var allErrors = new List<(string Contract, Location Location, string Error)>();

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

                // A loop or recursive call with no termination measure (a lowering rule) is itself an obligation:
                // callers are proved as if the call returns, so it is an error even with no contracts (#146).
                var knownSource = allErrors.Count > 0 &&
                    (allErrors.Any(e => e.Error.StartsWith(CfgSsaLowerer.RuleMarker, StringComparison.Ordinal)) ||
                     HasKnownObligationSource(opCtx.Compilation, method, opCtx.OperationBlocks, closedEnums, nonDefaultImmArr));
                // A caller is proved as if each call returns normally with a value of the declared type (not null when it
                // is not nullable), and from a helper with no contracts that is all it knows. A method whose code was not
                // checked has not earned that: `(o as Square)!` returns null and `s switch { Square => 1 }` throws. So it
                // is a warning only when no code here may call it; otherwise it is an error (#243 review).
                var reliedOn = allErrors.Count > 0 && allObligations.Count == 0 && !knownSource &&
                    MayBeCalledFromHere(method, mentionedNames.Value);
                var selection = CheckSelectionKernel.Select(
                    allObligations.Count,
                    loweringFailed: allErrors.Count > 0,
                    knownObligationSource: knownSource || reliedOn);
                if (selection == MethodCheck.NothingToProve)
                {
                    // Nothing is proved, but preconditions no input can meet still mean the method can never be called (#79).
                    new VacuityCheck(opCtx, method, closedEnums, nonDefaultImmArr, msbuildZ3Path, sourceTree?.FilePath, typeChecks, msbuildCacheDir, cacheOnly)
                        .CheckEntry(lowerer);
                    return;
                }

                foreach (var err in allErrors)
                {
                    opCtx.ReportDiagnostic(selection == MethodCheck.UnsupportedWarning
                        ? UncheckedMethodWarning(method, err)
                        : UnsupportedContractError(method, reliedOn
                            ? (err.Contract, err.Location, err.Error.TrimEnd() + " " + ReliedOnNote)
                            : err));
                }

                var reportedFailures = new HashSet<(int Start, int Length, string Kind, string Contract)>();
                var longestRefutedPreamble = -1;
                var hadCacheMiss = false;

                foreach (var ob in allObligations)
                {
                    opCtx.CancellationToken.ThrowIfCancellationRequested();
                    var script = BuildQueryScript(ob);
                    var satEvals = SmtCounterexampleAnalyzer.BuildSatEvalExprs(ob.ResultSmtTerm, ob.GoalClauses);
                    var span = ob.Location.GetMappedLineSpan();
                    var symbolName = method.ContainingType is { } ct ? $"{ct.Name}.{method.Name}" : method.Name;
                    var prevContext = Z3SolverRunner.CurrentCallContext.Value;
                    Z3SolverRunner.CurrentCallContext.Value = new SolverCallContext(
                        symbolName,
                        ob.Kind,
                        OneLine(ob.ContractText),
                        span.Path ?? sourceTree?.FilePath ?? string.Empty,
                        span.StartLinePosition.Line + 1);
                    SmtQueryResult result;
                    try
                    {
                        result = obligationTimeoutMs is int customTimeout
                            ? Z3SolverRunner.Execute(script, msbuildZ3Path, sourceTree?.FilePath, timeoutMs: customTimeout, satEvalExprs: satEvals, rlimit: obligationRlimit, cacheDirectory: msbuildCacheDir, cancellationToken: opCtx.CancellationToken, cacheOnly: cacheOnly)
                            : Z3SolverRunner.Execute(script, msbuildZ3Path, sourceTree?.FilePath, satEvalExprs: satEvals, rlimit: obligationRlimit, cacheDirectory: msbuildCacheDir, cancellationToken: opCtx.CancellationToken, cacheOnly: cacheOnly);
                    }
                    finally
                    {
                        Z3SolverRunner.CurrentCallContext.Value = prevContext;
                    }
                    if (result.CacheMiss)
                    {
                        hadCacheMiss = true;
                        continue;
                    }
                    var verdict = ProofKernel.Decide(result.Status);

                    if (verdict == ObligationVerdict.Proved)
                    {
                        continue;
                    }

                    if (verdict == ObligationVerdict.SolverMissing)
                    {
                        if (Interlocked.Exchange(ref reportedUnavailable, 1) == 0)
                        {
                            var z3Loc = method.Locations.FirstOrDefault() ?? ob.Location;
                            var blocks = ProofKernel.BlocksBuild(verdict, allowMissingSolver);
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
                            opCtx.ReportDiagnostic(Diagnostic.Create(
                                VerifiableDescriptors.Z3SolverUnavailable,
                                Location.None,
                                blocks ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
                                additionalLocations: null,
                                properties: null,
                                elmMissing));
                        }
                        return;
                    }

                    if (verdict == ObligationVerdict.Refuted)
                    {
                        longestRefutedPreamble = Math.Max(longestRefutedPreamble, ob.ScriptPreamble.Length);
                        var dedupKey = (ob.Location.SourceSpan.Start, ob.Location.SourceSpan.Length, ob.Kind, ob.ContractText);
                        if (!reportedFailures.Add(dedupKey))
                        {
                            continue;
                        }

                        var insight = SmtCounterexampleAnalyzer.Analyze(result.Model, ob.GoalClauses);
                        var ceSummary = FormatCounterexampleSummary(ob, result.Model, insight.EvaluatedResult);
                        var baseFixHint = GetFixHint(ob);
                        var combinedFixHint = insight.BoundaryHint is not null
                            ? $"{baseFixHint} {insight.BoundaryHint}"
                            : baseFixHint;
                        var agentPayload = isAgentMode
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

                        opCtx.ReportDiagnostic(Diagnostic.Create(
                            VerifiableDescriptors.ProofObligationFailed,
                            ob.Location,
                            additionalLocations: additionalLocs,
                            properties: BuildAgentProperties(method, ob, combinedFixHint, BuildCounterexampleJson(ob, result)),
                            elmFail));
                    }
                    else
                    {
                        // ObligationVerdict.Undecided: never silently treated as proved.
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
                        opCtx.ReportDiagnostic(Diagnostic.Create(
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
                }

                // Vacuity: if the premises themselves contradict, every goal above was "proved" without meaning
                // anything. Assertions only accumulate, so the longest preamble contains every premise of the method.
                // A refuted goal shows its own premises are satisfiable, which settles it only if it saw all of them.
                if (allObligations.Count > 0 && !hadCacheMiss)
                {
                    var vacuity = new VacuityCheck(opCtx, method, closedEnums, nonDefaultImmArr, msbuildZ3Path, sourceTree?.FilePath, typeChecks, msbuildCacheDir, cacheOnly);
                    var allPremises = allObligations.OrderByDescending(o => o.ScriptPreamble.Length).First().ScriptPreamble;
                    var (premises, premisesCacheMiss) = longestRefutedPreamble < allPremises.Length
                        ? vacuity.RunCore(allPremises)
                        : (SmtStatus.Sat, false);

                    if (!premisesCacheMiss)
                    {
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
            });
        });
    }

    /// <summary>
    /// The operation blocks of a method that are lowered: its body (whose graph includes a constructor's
    /// <c>: base(...)</c> or <c>: this(...)</c> call), or, for a primary constructor, which has no body, the call of the
    /// base constructor in the type's base list (<c>record D() : Base(0)</c>), so its arguments are checked against that
    /// constructor's preconditions like any other call (#108).
    /// </summary>
    internal static bool IsLoweredBlock(IOperation block) =>
        block is IBlockOperation or IMethodBodyOperation or IConstructorBodyOperation ||
        block is IFieldInitializerOperation { InitializedFields.Length: > 0 } or IPropertyInitializerOperation ||
        block is IInvocationOperation { Syntax: Microsoft.CodeAnalysis.CSharp.Syntax.PrimaryConstructorBaseTypeSyntax };

    /// <summary>
    /// The constructor a field or property initializer is checked in: for an instance member, the primary
    /// constructor, whose parameters it may read, or else the type's first instance constructor (an initializer
    /// cannot read the parameters of any other); for a static member, the static constructor. Null for a member with
    /// no initializer here.
    /// </summary>
    private static IMethodSymbol? InitializingConstructor(OperationBlockAnalysisContext opCtx)
    {
        if (opCtx.OwningSymbol is not { ContainingType: { } type } owner ||
            !opCtx.OperationBlocks.Any(b => b is IFieldInitializerOperation or IPropertyInitializerOperation))
        {
            return null;
        }

        if (owner.IsStatic)
        {
            // The static constructor, written or the one the compiler makes to run the static initializers (#116).
            return type.StaticConstructors.FirstOrDefault();
        }

        return type.InstanceConstructors.FirstOrDefault(c =>
                   c.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is Microsoft.CodeAnalysis.CSharp.Syntax.TypeDeclarationSyntax) ??
               type.InstanceConstructors.FirstOrDefault(c => !c.IsImplicitlyDeclared || c.Parameters.Length == 0);
    }

    /// <summary>
    /// The entry check of <see cref="VacuityCheck.CheckEntry"/> for a method whose body is not lowered (a <c>Spec.Hole</c>).
    /// </summary>
    private static void CheckEntryOnly(
        OperationBlockAnalysisContext opCtx,
        IMethodSymbol method,
        bool closedEnums,
        bool nonDefaultImmArr,
        string? z3Path,
        string? sourceFilePath,
        TypeRuleChecks typeChecks,
        string? cacheDirectory = null,
        bool cacheOnly = false)
    {
        var body = opCtx.OperationBlocks.FirstOrDefault(IsLoweredBlock);
        if (body is null) return;

        var lowerer = new CfgSsaLowerer(opCtx.Compilation, method, closedEnums: closedEnums, nonDefaultImmutableArrays: nonDefaultImmArr);
        try
        {
            var outcome = lowerer.LowerEntry(opCtx.GetControlFlowGraph(body), opCtx.OperationBlocks);

            // A contract that cannot be translated is reported elsewhere (VER101 once the hole is filled); a partial
            // premise set is not checked here.
            if (outcome.Errors.Count > 0) return;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return;
        }

        new VacuityCheck(opCtx, method, closedEnums, nonDefaultImmArr, z3Path, sourceFilePath, typeChecks, cacheDirectory, cacheOnly).CheckEntry(lowerer);
    }

    /// <summary>
    /// The one-answer check (requirement R5, build option <c>VerifiableRequireOneAnswer</c>): an unmarked method whose
    /// contract allows two different results is <c>VER410</c>; one Z3 could not decide is <c>VER411</c>.
    /// </summary>
    private static void ReportOneAnswer(
        OperationBlockAnalysisContext opCtx,
        IMethodSymbol method,
        string? z3Path,
        bool closedEnums,
        bool nonDefaultImmArr,
        string? cacheDirectory = null,
        bool cacheOnly = false)
    {
        var outcome = OneAnswerCheck.Check(opCtx.Compilation, method, z3Path, OneAnswerTimeoutMs, closedEnums, nonDefaultImmArr, cacheDirectory, opCtx.CancellationToken, cacheOnly);
        if (outcome.CacheMiss) return;
        var location = method.Locations.FirstOrDefault() ?? Location.None;
        switch (outcome.Status)
        {
            case OneAnswerStatus.Open:
            {
                var input = outcome.Input.Count == 0
                    ? "(no input)"
                    : string.Join(", ", outcome.Input.Select(kv => $"{kv.Key} = {kv.Value}"));
                var summary =
                    $"The contract of {outcome.Symbol} allows more than one result: for {input} both {outcome.Result1} and {outcome.Result2} meet it.";
                var elm = ElmDiagnosticFormatter.Format(
                    "CONTRACT ALLOWS MORE THAN ONE RESULT",
                    location,
                    $"`{outcome.Symbol}` can return different results for the same input and still meet its contract, so a body that passes the proof may not be the one intended.",
                    counterexample: $"{input}\n    result 1 = {outcome.Result1}\n    result 2 = {outcome.Result2}",
                    fixHint: "Fix: Strengthen `Spec.Ensures` until one answer remains, or send the gap back to the spec author as a question. If several answers really are acceptable, mark the method `[AnyValidResult(\"why\")]`.",
                    summary: summary);
                opCtx.ReportDiagnostic(Diagnostic.Create(VerifiableDescriptors.OpenContract, location, elm));
                break;
            }
            case OneAnswerStatus.Inconclusive when outcome.Reason is not null && !outcome.Reason.StartsWith("Z3 was not found", StringComparison.Ordinal):
            {
                var summary = $"Could not decide whether the contract of {outcome.Symbol} fixes one result: {OneLine(outcome.Reason)}";
                var elm = ElmDiagnosticFormatter.Format(
                    "COULD NOT TELL IF THE CONTRACT FIXES ONE RESULT",
                    location,
                    $"The one-answer check on `{outcome.Symbol}` was inconclusive.",
                    explanation: outcome.Reason,
                    fixHint: "Fix: Simplify the contract, or add `[AnyValidResult(\"why\")]` if several answers are acceptable.",
                    summary: summary);
                opCtx.ReportDiagnostic(Diagnostic.Create(VerifiableDescriptors.OneAnswerInconclusive, location, elm));
                break;
            }
        }
    }

    /// <summary>Time Z3 gets for one one-answer query.</summary>
    private const int OneAnswerTimeoutMs = 10_000;

    /// <summary>Premise checks Z3 could not decide, remembered for the life of the process so they are not retried on every build.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> UndecidedPremiseChecks = new(StringComparer.Ordinal);

    /// <summary>
    /// Z3's deterministic work budget for a premise check (about one second on a typical machine). Using a work
    /// budget rather than the clock makes "undecided" (VER106) the same answer on a fast laptop and a busy CI
    /// runner, so a build cannot pass or fail by timing. Easy checks use a tiny fraction of it.
    /// </summary>
    internal const int PremiseCheckResourceLimit = 5_000_000;

    /// <summary>Wall-clock backstop only; the resource limit above normally decides first.</summary>
    private const int PremiseCheckTimeoutMs = 10_000;

    /// <summary>
    /// Checks that the assumptions behind a method's proofs can hold: all of them at once (<c>VER105</c>), and each
    /// callee guarantee at the call that assumes it (<c>VER105</c> at the call). Checks Z3 cannot decide are
    /// collected and reported once per method (<c>VER106</c>).
    /// </summary>
    private sealed class VacuityCheck(
        OperationBlockAnalysisContext opCtx,
        IMethodSymbol method,
        bool closedEnums,
        bool nonDefaultImmArr,
        string? msbuildZ3Path,
        string? sourceFilePath,
        TypeRuleChecks? typeChecks = null,
        string? cacheDirectory = null,
        bool cacheOnly = false)
    {
        private CfgSsaLowerer? _tracking;
        private List<ProofObligation>? _trackedObligations;

        private string Display => $"{method.ContainingType?.Name}.{method.Name}";

        /// <summary>Descriptions of the checks Z3 could not decide.</summary>
        public List<string> Undecided { get; } = new();

        /// <summary>Runs one premise check with the short timeout. Undecided scripts are remembered and not retried.</summary>
        public (SmtStatus Status, bool CacheMiss) RunCore(string script) =>
            RunPremiseCheckCore(script, msbuildZ3Path, sourceFilePath, cacheDirectory, opCtx.CancellationToken, cacheOnly);

        /// <summary>Runs one premise check with the short timeout. Undecided scripts are remembered and not retried.</summary>
        public SmtStatus Run(string script) => RunCore(script).Status;

        /// <summary>
        /// Whether a type whose rules admit no value already reports this method's contradiction (at the type), so the
        /// method is not reported again.
        /// </summary>
        public bool CoveredByTypeReport => typeChecks is not null && typeChecks.CoversMethod(method, opCtx.CancellationToken);

        /// <summary>
        /// Checks that the method can be called at all: its preconditions together with the rules of its receiver's and
        /// parameters' types (<c>VER105</c>, or <c>VER106</c> when Z3 cannot decide). Used where the main check does
        /// not run: a method with nothing to prove, and a method whose body is a <c>Spec.Hole</c>.
        /// </summary>
        public void CheckEntry(CfgSsaLowerer lowerer)
        {
            // Only rules someone wrote can clash; the built-in facts about int ranges, strings and collections cannot.
            if (lowerer.EntryUserRuleCount == 0) return;

            var (status, cacheMiss) = RunCore(lowerer.PremisePrefix(lowerer.EntryAssertionCount));
            if (cacheMiss || status == SmtStatus.SolverUnavailable) return;
            if (ProofKernel.PremisesContradict(status))
            {
                if (!CoveredByTypeReport) ReportContradictoryPremises(entryOnly: true);
            }
            else if (VacuityKernel.CheckUndecided(status))
            {
                Undecided.Add("whether the method's preconditions and the rules of its parameter types can all hold at once");
            }

            ReportUndecided();
        }

        /// <summary>
        /// Checks each callee guarantee against the premises on its path. Called unless the method's premises as a whole
        /// are known to contradict; <paramref name="wholeMethod"/> is the answer of that check.
        /// </summary>
        public void CheckCalleeGuarantees(CfgSsaLowerer lowerer, SmtStatus wholeMethod)
        {
            foreach (var (i, g, verdict) in ClassifyCalleeGuarantees(lowerer, Run, wholeMethod))
            {
                if (verdict == GuaranteeVerdict.Impossible)
                {
                    ReportImpossibleGuarantee(i, g);
                }
                else if (verdict == GuaranteeVerdict.Undecided && !cacheOnly)
                {
                    Undecided.Add($"whether `{g.Label}` can hold at the call on line {g.CallLocation.GetLineSpan().StartLinePosition.Line + 1}");
                }
            }
        }

        public void ReportContradictoryPremises(bool entryOnly = false)
        {
            var lines = new List<string>();
            if (entryOnly)
            {
                var tracking = TrackedEntry();
                if (tracking is not null)
                {
                    lines.AddRange(ExplainConflict(tracking.PremisePrefix(tracking.EntryAssertionCount)));
                }
            }
            else
            {
                var obligations = TrackedObligations();
                if (obligations.Count > 0)
                {
                    var namedPremises = obligations.OrderByDescending(o => o.ScriptPreamble.Length).First().ScriptPreamble;
                    lines.AddRange(ExplainConflict(namedPremises));
                }
            }

            var loc = method.Locations.FirstOrDefault() ?? Location.None;
            var conflict = lines.Count > 0
                ? "These assumptions cannot all hold at once:\n    - " + string.Join("\n    - ", lines)
                : "Z3 could not narrow the conflict down to named assumptions.";
            var elm = ElmDiagnosticFormatter.Format(
                "CONTRADICTORY PREMISES",
                loc,
                entryOnly
                    ? $"No input satisfies the preconditions of `{Display}` together with the rules of its parameter types, so it can never be called, and any proof about it, true or false, would pass for nothing."
                    : $"No input satisfies the assumptions of `{Display}`, so Z3 would \"prove\" any contract here, true or false. Its proofs have been rejected.",
                explanation: conflict,
                fixHint: "Fix: Correct the conflicting rules (`Spec.Requires`, `[Invariant]`, `[TypeAlias<T>]`, or a callee's `Spec.Ensures` / `[PureAxiom]`) so that at least one input satisfies them all. Only the `Spec.Requires` calls at the top of a method count as entry preconditions.",
                summary: $"Premises of {Display} contradict each other, so its proofs are vacuous" +
                         (lines.Count > 0 ? ": " + OneLine(string.Join("; ", lines)) : "."));
            opCtx.ReportDiagnostic(Diagnostic.Create(VerifiableDescriptors.ContradictoryPremises, loc, elm));
        }

        private void ReportImpossibleGuarantee(int index, CalleeGuarantee g)
        {
            // The lowering is deterministic, so the tracked run records the same guarantee at the same index.
            TrackedObligations();
            var lines = new List<string>();
            if (_tracking!.CalleeGuarantees.Count > index)
            {
                var tracked = _tracking.CalleeGuarantees[index];
                var named = _tracking.GuaranteePremises(tracked) +
                            $"\n(assert (! {tracked.Context} :named vacuity_call_context))" +
                            $"\n(assert (! {tracked.Guarantee} :named vacuity_guarantee))\n";
                lines.AddRange(ExplainConflict(named));
            }

            var conflict = lines.Count > 0
                ? "Given the path to this call and the callee's preconditions, it clashes with:\n    - " + string.Join("\n    - ", lines)
                : "It contradicts itself, the path to this call, or the callee's preconditions.";
            var elm = ElmDiagnosticFormatter.Format(
                "CONTRADICTORY PREMISES",
                g.CallLocation,
                $"The guarantee `{g.Label}` cannot hold where `{Display}` calls it, although the call is reachable. Every goal after the call on this path would be \"proved\" without meaning anything, so they have been rejected.",
                spirit: g.Reason,
                explanation: conflict,
                fixHint: "Fix: Correct the callee's `Spec.Ensures` / `[PureAxiom]` so that it can hold for every input its preconditions allow, or correct the assumptions it clashes with.",
                summary: $"Guarantee {OneLine(g.Label)} cannot hold where {Display} calls it, so proofs after the call are vacuous: fix the guarantee" +
                         (lines.Count > 0 ? " or what it clashes with: " + OneLine(string.Join("; ", lines)) : "."),
                relatedLocation: g.GuaranteeLocation,
                relatedHeading: "The guarantee is declared here:");
            var additional = g.GuaranteeLocation is { IsInSource: true } gl && gl != g.CallLocation ? new[] { gl } : null;
            opCtx.ReportDiagnostic(Diagnostic.Create(VerifiableDescriptors.ContradictoryPremises, g.CallLocation, additionalLocations: additional, elm));
        }

        public void ReportUndecided()
        {
            if (Undecided.Count == 0) return;

            var loc = method.Locations.FirstOrDefault() ?? Location.None;
            var elm = ElmDiagnosticFormatter.Format(
                "VACUITY CHECK UNDECIDED",
                loc,
                $"Z3 could not decide, within its fixed work budget, whether the assumptions behind the proofs in `{Display}` can hold. If they cannot, those proofs are vacuous: they would pass even for false contracts.",
                explanation: "Undecided:\n    - " + string.Join("\n    - ", Undecided),
                fixHint: "Fix: Simplify the contracts this method relies on (its `Spec.Requires`, the types it uses, and the `Spec.Ensures` of the methods it calls), especially non-linear arithmetic and quantifiers, or split the method into smaller helpers with their own contracts.",
                summary: $"Could not check that the assumptions of {Display} can hold, so its proofs may be vacuous: simplify the contracts it relies on or split it into helpers.");
            opCtx.ReportDiagnostic(Diagnostic.Create(VerifiableDescriptors.VacuityCheckUndecided, loc, elm));
        }

        /// <summary>Lowers the method's entry again with named premises, so an unsat core can say which assumptions clash.</summary>
        private CfgSsaLowerer? TrackedEntry()
        {
            var body = opCtx.OperationBlocks.FirstOrDefault(IsLoweredBlock);
            if (body is null) return null;

            _tracking = new CfgSsaLowerer(
                opCtx.Compilation,
                method,
                trackProofPremises: true,
                closedEnums: closedEnums,
                nonDefaultImmutableArrays: nonDefaultImmArr);
            _tracking.LowerEntry(opCtx.GetControlFlowGraph(body), opCtx.OperationBlocks);
            return _tracking;
        }

        /// <summary>Lowers the method again with named premises, so an unsat core can say which assumptions clash.</summary>
        private List<ProofObligation> TrackedObligations()
        {
            if (_trackedObligations is not null) return _trackedObligations;

            _tracking = new CfgSsaLowerer(
                opCtx.Compilation,
                method,
                trackProofPremises: true,
                closedEnums: closedEnums,
                nonDefaultImmutableArrays: nonDefaultImmArr);
            _trackedObligations = new List<ProofObligation>();
            foreach (var block in opCtx.OperationBlocks)
            {
                if (IsLoweredBlock(block))
                {
                    _trackedObligations.AddRange(_tracking.Lower(opCtx.GetControlFlowGraph(block), opCtx.OperationBlocks).Obligations);
                }
            }

            return _trackedObligations;
        }

        /// <summary>Names the assumptions in the unsat core of a script of named premises.</summary>
        private List<string> ExplainConflict(string namedScript) =>
            VerifiableSmtAnalyzer.ExplainConflict(namedScript, _tracking!.Premises, msbuildZ3Path, sourceFilePath, opCtx.CancellationToken, cacheOnly);
    }

    /// <summary>
    /// The verdict on each callee guarantee that a later goal can rely on, checked against the premises on its path
    /// (<see cref="CfgSsaLowerer.GuaranteePremises"/>: the assumptions made before it, and the facts stated after it).
    /// <paramref name="wholeMethod"/> is the answer of the check of the method's premises as a whole.
    /// </summary>
    private static IEnumerable<(int Index, CalleeGuarantee Guarantee, GuaranteeVerdict Verdict)> ClassifyCalleeGuarantees(
        CfgSsaLowerer lowerer, Func<string, SmtStatus> run, SmtStatus wholeMethod)
    {
        var guarantees = lowerer.CalleeGuarantees;
        for (var i = 0; i < guarantees.Count; i++)
        {
            var g = guarantees[i];

            // Only goals emitted after the guarantee can rely on it.
            if (g.ObligationsBefore >= lowerer.ObligationCount) continue;

            // An unconditional guarantee is part of the premise set, so it can hold when that set was shown to hold.
            if (g.Context == "true" && VacuityKernel.SkipsUnconditionalGuarantee(wholeMethod)) continue;

            var prefix = lowerer.GuaranteePremises(g);
            var withGuarantee = run(VacuityKernel.GuaranteeQuery(prefix, g.Context, g.Guarantee));
            var withoutGuarantee = VacuityKernel.NeedsReachabilityCheck(withGuarantee)
                ? run(VacuityKernel.ReachabilityQuery(prefix, g.Context))
                : withGuarantee;

            yield return (i, g, VacuityKernel.ClassifyGuarantee(withGuarantee, withoutGuarantee));
        }
    }

    /// <summary>
    /// The analyzer's verdict on a lowered method, without reporting anything: true only when every obligation is
    /// proved, the premises can all hold at once, and every callee guarantee a goal relies on can hold where it is
    /// assumed. This is the check that makes the analyzer report nothing for a method; the nullability suppressor
    /// uses it so that a warning is hidden only by a proof the analyzer accepts (#150).
    /// </summary>
    internal static bool ProvesWithoutVacuity(
        CfgSsaLowerer lowerer,
        IReadOnlyList<ProofObligation> obligations,
        string? msbuildZ3Path,
        string? sourceFilePath,
        string? cacheDirectory = null,
        CancellationToken cancellationToken = default,
        bool cacheOnly = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (obligations.Count == 0) return false;

        foreach (var ob in obligations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = Z3SolverRunner.Execute(BuildQueryScript(ob), msbuildZ3Path, sourceFilePath, cacheDirectory: cacheDirectory, cancellationToken: cancellationToken, cacheOnly: cacheOnly);
            if (result.CacheMiss || ProofKernel.Decide(result.Status) != ObligationVerdict.Proved) return false;
        }

        // Assertions only accumulate, so the longest preamble holds every premise of the method.
        var allPremises = obligations.OrderByDescending(o => o.ScriptPreamble.Length).First().ScriptPreamble;
        var (premises, premisesCacheMiss) = RunPremiseCheckCore(allPremises, msbuildZ3Path, sourceFilePath, cacheDirectory, cancellationToken, cacheOnly);
        if (premisesCacheMiss || premises != SmtStatus.Sat) return false;

        foreach (var g in ClassifyCalleeGuarantees(
                     lowerer,
                     script =>
                     {
                         var (s, _) = RunPremiseCheckCore(script, msbuildZ3Path, sourceFilePath, cacheDirectory, cancellationToken, cacheOnly);
                         return s;
                     },
                     premises))
        {
            if (g.Verdict is not (GuaranteeVerdict.CanHold or GuaranteeVerdict.Unreachable))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Reads <c>VerifiableZ3MemoryMB</c>: a whole number of MB from 1 to <see cref="Z3SolverRunner.MaxMemoryMb"/>. Anything
    /// else (unset, zero, negative, text) gives null, which means the default budget, never "no limit".
    /// </summary>
    internal static int? ParseMemoryMb(string? text) =>
        int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var mb) &&
        mb >= 1 && mb <= Z3SolverRunner.MaxMemoryMb
            ? mb
            : null;

    /// <summary>Runs one premise check with the short timeout. Undecided scripts are remembered and not retried (unless skipped in cache-only mode).</summary>
    internal static (SmtStatus Status, bool CacheMiss) RunPremiseCheckCore(
        string script,
        string? msbuildZ3Path,
        string? sourceFilePath,
        string? cacheDirectory = null,
        CancellationToken cancellationToken = default,
        bool cacheOnly = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var key = Z3SolverRunner.ComputeSha256(script);
        if (UndecidedPremiseChecks.ContainsKey(key)) return (SmtStatus.Unknown, false);

        // The option sets a work budget only; it adds no assertion, so it cannot change sat or unsat.
        var result = Z3SolverRunner.Execute(script, msbuildZ3Path, sourceFilePath, timeoutMs: PremiseCheckTimeoutMs, rlimit: PremiseCheckResourceLimit, cacheDirectory: cacheDirectory, cancellationToken: cancellationToken, cacheOnly: cacheOnly);
        if (result.CacheMiss)
        {
            return (SmtStatus.Unknown, true);
        }

        var status = result.Status;
        if (status != SmtStatus.SolverUnavailable && VacuityKernel.CheckUndecided(status))
        {
            UndecidedPremiseChecks.TryAdd(key, 0);
        }

        return (status, false);
    }

    /// <summary>Runs one premise check with the short timeout. Undecided scripts are remembered and not retried.</summary>
    internal static SmtStatus RunPremiseCheck(
        string script,
        string? msbuildZ3Path,
        string? sourceFilePath,
        string? cacheDirectory = null,
        CancellationToken cancellationToken = default,
        bool cacheOnly = false) =>
        RunPremiseCheckCore(script, msbuildZ3Path, sourceFilePath, cacheDirectory, cancellationToken, cacheOnly).Status;

    /// <summary>
    /// Names the assumptions in the unsat core of a script of named premises, one line each: the kind of rule, the rule,
    /// its clause ID (<c>clause:</c> on a <c>Spec</c> call, <c>Clause =</c> on an attribute), where it is written, and why.
    /// </summary>
    internal static List<string> ExplainConflict(
        string namedScript,
        IReadOnlyList<NamedPremise> premises,
        string? msbuildZ3Path,
        string? sourceFilePath,
        CancellationToken cancellationToken = default,
        bool cacheOnly = false)
    {
        var lines = new List<string>();
        var core = Z3SolverRunner.ExecuteWithUnsatCore(namedScript, msbuildZ3Path, sourceFilePath, cancellationToken: cancellationToken, cacheOnly: cacheOnly);
        if (core.CacheMiss || core.Status != SmtStatus.Unsat) return lines;

        var byId = premises.ToDictionary(p => p.Id, StringComparer.Ordinal);
        foreach (var id in core.UnsatCore)
        {
            if (!byId.TryGetValue(id, out var premise) || premise.Kind == "SsaBinding") continue;
            var clause = premise.Clause is null ? string.Empty : $" [clause {premise.Clause}]";
            var where = premise.FilePath is null
                ? string.Empty
                : $" ({System.IO.Path.GetFileName(premise.FilePath)}:{premise.Line})";
            var why = string.IsNullOrWhiteSpace(premise.Reason) || premise.Label.Contains(premise.Reason!.Trim())
                ? string.Empty
                : $" — {premise.Reason!.Trim()}";
            lines.Add($"{premise.Kind}: {premise.Label}{clause}{where}{why}");
        }

        return lines;
    }

    internal static string BuildQueryScript(ProofObligation ob) =>
        ProofKernel.BuildRefutationQuery(ob.ScriptPreamble, ob.PathCondition ?? string.Empty, ob.GoalTerm);

    /// <summary>
    /// Callers of a virtual method are proved against the base method's contracts. An override is not checked against
    /// them, so rather than let it break the promise silently it is rejected.
    /// </summary>
    private static Diagnostic OverrideOfContractedMethodError(IMethodSymbol method, IMethodSymbol baseMethod)
    {
        var display = $"{method.ContainingType?.Name}.{method.Name}";
        var baseDisplay = $"{baseMethod.ContainingType?.Name}.{baseMethod.Name}";
        var loc = method.Locations.FirstOrDefault(l => l.IsInSource) ?? Location.None;
        var verb = baseMethod.ContainingType?.TypeKind == TypeKind.Interface ? "implements" : "overrides";
        var elm = ElmDiagnosticFormatter.Format(
            "OVERRIDE OF A CONTRACTED METHOD",
            loc,
            $"`{display}` {verb} `{baseDisplay}`, which has `Spec.Requires`/`Spec.Ensures`, and an override or implementation is not checked against those contracts.",
            explanation: "A caller that holds the base type is proved against the base method's contracts, but the call runs the override. If the override breaks the promise, the proof is wrong.",
            fixHint: verb == "implements"
                ? $"Do not implement `{baseDisplay}` in `[Verifiable]` code: keep the interface's default method, or move its contract to a method of the type."
                : $"Do not override `{baseDisplay}` in `[Verifiable]` code. Make the contracted method non-virtual (or `sealed`), or move the varying behaviour into a separate method that has no contracts of its own.",
            summary: $"{display} {verb} contracted {baseDisplay}; it is not checked against those contracts. Do not {(verb == "implements" ? "implement" : "override")} it.");
        return Diagnostic.Create(VerifiableDescriptors.InvalidContractExpression, loc, elm);
    }

    private static Diagnostic UnsupportedContractError(IMethodSymbol method, (string Contract, Location Location, string Error) err)
    {
        if (err.Error.StartsWith(CfgSsaLowerer.RuleMarker, StringComparison.Ordinal))
        {
            return LoweringRuleError(method, err);
        }

        var elmErr = ElmDiagnosticFormatter.Format(
            "UNSUPPORTED CONTRACT",
            err.Location,
            $"Could not translate contract `{err.Contract}` in `{method.ContainingType?.Name}.{method.Name}` into an SMT formula.",
            explanation: $"Reason: {err.Error}",
            fixHint: "Rewrite the predicate using supported deterministic C# boolean, arithmetic, string, or immutable collection expressions.",
            summary: $"Unsupported contract in {method.ContainingType?.Name}.{method.Name}: {OneLine(err.Contract)} — {OneLine(err.Error)}");
        return Diagnostic.Create(VerifiableDescriptors.InvalidContractExpression, err.Location, elmErr);
    }

    /// <summary>A rule of the lowerer about loops or recursion (see <c>CfgSsaLowerer.Loops.cs</c>): headline, why, fix.</summary>
    private static Diagnostic LoweringRuleError(IMethodSymbol method, (string Contract, Location Location, string Error) err)
    {
        var lines = err.Error.Substring(CfgSsaLowerer.RuleMarker.Length).Split('\n');
        var headline = lines[0];
        var why = lines.Length > 1 && lines[1].StartsWith("Why: ", StringComparison.Ordinal) ? lines[1].Substring(5) : null;
        var fix = lines.Length > 2 && lines[2].StartsWith("Fix: ", StringComparison.Ordinal) ? lines[2] : null;
        var elm = ElmDiagnosticFormatter.Format(
            "UNSUPPORTED CONTRACT",
            err.Location,
            headline,
            explanation: why,
            fixHint: fix,
            summary: $"{OneLine(headline)} {(fix is null ? string.Empty : OneLine(fix))}".TrimEnd());
        return Diagnostic.Create(VerifiableDescriptors.InvalidContractExpression, err.Location, elm);
    }

    /// <summary>
    /// A method with no contracts whose code cannot be translated. It may still hide an obligation (a division,
    /// a callee precondition), so it is reported instead of passing as proved, but only as a warning.
    /// </summary>
    private static Diagnostic UncheckedMethodWarning(IMethodSymbol method, (string Contract, Location Location, string Error) err)
    {
        if (err.Error.StartsWith(CfgSsaLowerer.RuleMarker, StringComparison.Ordinal))
        {
            // Only the headline: the rest of a rule's text is written for an error on a method that has contracts.
            err = (err.Contract, err.Location, err.Error.Substring(CfgSsaLowerer.RuleMarker.Length).Split('\n')[0]);
        }

        var display = $"{method.ContainingType?.Name}.{method.Name}";
        var elm = ElmDiagnosticFormatter.Format(
            "METHOD NOT CHECKED",
            err.Location,
            $"`{display}` has no contracts, but its code could not be translated into SMT, so it was not checked for hidden obligations such as division by zero or a callee's `Spec.Requires`.",
            explanation: $"Reason: {err.Error}",
            fixHint: "Rewrite the code using supported deterministic C# expressions, or mark the method `[Unverifiable]` if it does not need to be proved.",
            summary: $"{display} was not checked ({OneLine(err.Error).TrimEnd('.')}). Rewrite it with supported code, or mark it [Unverifiable].");
        return Diagnostic.Create(
            VerifiableDescriptors.InvalidContractExpression,
            err.Location,
            DiagnosticSeverity.Warning,
            additionalLocations: null,
            properties: null,
            elm);
    }

    internal const string ReliedOnNote =
        "Code that calls this method is proved as if the call returns normally with a value of its declared type, so a method other code may call must be checked: rewrite it with supported code, or move the code out of verified code and mark it [Unverifiable].";

    /// <summary>
    /// Whether code in this compilation may call <paramref name="method"/>, read generously: any method other than a plain
    /// named one (a constructor, accessor, operator, conversion or explicit interface implementation), one the language
    /// calls by its name without the name being written (<c>foreach</c>, <c>using</c>, deconstruction, collection
    /// initializers, <c>await</c>, a record's <c>Equals(R? other)</c> behind its <c>==</c>), or one whose name any code mentions.
    /// A static constructor counts: it runs before the type is first used, and a throw there fails that use. A wrong yes only makes an
    /// untranslatable method an error instead of a warning.
    /// </summary>
    private static bool MayBeCalledFromHere(IMethodSymbol method, HashSet<string> mentionedNames) =>
        method.MethodKind != MethodKind.Ordinary ||
        ImplicitlyCalledNames.Contains(method.Name) ||
        // A record's `==` and `Equals(object)` call its `Equals(R? other)`.
        (method.Name == "Equals" && method.ContainingType is { IsRecord: true } record && method.Parameters.Length == 1 &&
         SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type.WithNullableAnnotation(NullableAnnotation.None), record)) ||
        mentionedNames.Contains(method.Name);

    private static readonly HashSet<string> ImplicitlyCalledNames = new(StringComparer.Ordinal)
    {
        "GetEnumerator", "GetAsyncEnumerator", "MoveNext", "MoveNextAsync", "Dispose", "DisposeAsync", "Deconstruct",
        "GetAwaiter", "GetResult", "Add", "Slice", "GetPinnableReference", "GetHashCode", "ToString",
        "PrintMembers", "CompareTo", "Invoke",
    };

    /// <summary>Every simple name written anywhere in the compilation's source (a call, a method group, <c>nameof</c>, ...).</summary>
    private static HashSet<string> MentionedNames(Compilation compilation, System.Threading.CancellationToken cancellationToken)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tree in compilation.SyntaxTrees)
        {
            foreach (var node in tree.GetRoot(cancellationToken).DescendantNodes())
            {
                if (node is Microsoft.CodeAnalysis.CSharp.Syntax.SimpleNameSyntax name)
                {
                    names.Add(name.Identifier.ValueText);
                }
            }
        }

        return names;
    }

    /// <summary>
    /// A quick look at the source for code known to produce a proof obligation. It never decides whether a
    /// method is checked (every method is lowered); it only makes an untranslatable method an error rather
    /// than a warning. A miss here can therefore only turn an error into a warning, never into silence.
    /// </summary>
    private static bool HasKnownObligationSource(
        Compilation compilation,
        IMethodSymbol method,
        ImmutableArray<IOperation> blocks,
        bool closedEnums,
        bool nonDefaultImmutableArrays)
    {
        if (VerifiableSymbolHelpers.HasAttribute(method, VerifiableSymbolHelpers.CheckedArithmeticAttr) ||
            (method.ContainingType is not null && VerifiableSymbolHelpers.HasAttribute(method.ContainingType, VerifiableSymbolHelpers.CheckedArithmeticAttr)) ||
            (method.ContainingAssembly is not null && VerifiableSymbolHelpers.HasAttribute(method.ContainingAssembly, VerifiableSymbolHelpers.CheckedArithmeticAttr)) ||
            SmtTypeSystem.HasAnyInvariants(method.ReturnType) ||
            IsResultWithInvariantPayload(method.ReturnType) ||
            IsClosedEnumType(method.ReturnType, closedEnums) ||
            VerifiableSymbolHelpers.IsNonDefaultReturn(method, nonDefaultImmutableArrays) ||
            SmtTypeSystem.HasAnyNonDefaultImmutableArray(method.ReturnType, nonDefaultImmutableArrays))
        {
            return true;
        }

        foreach (var b in blocks)
        {
            foreach (var op in b.DescendantsAndSelf())
            {
                if (op is IConversionOperation convOp && CfgSsaLowerer.IsConversionChecked(convOp, compilation))
                {
                    return true;
                }

                // A cast that tests the runtime type throws or gives null where the model cannot say, and so does
                // anything bound at run time through `dynamic` (#243 review).
                if (op is IConversionOperation castOp && CfgSsaLowerer.UncheckedCastReason(castOp, compilation) is not null ||
                    op.Type?.TypeKind == TypeKind.Dynamic ||
                    op is IDynamicInvocationOperation or IDynamicMemberReferenceOperation or IDynamicIndexerAccessOperation or IDynamicObjectCreationOperation)
                {
                    return true;
                }

                if (op is IObjectCreationOperation objOp && objOp.Type is not null &&
                    SmtTypeSystem.HasAnyNonDefaultImmutableArray(objOp.Type, nonDefaultImmutableArrays))
                {
                    return true;
                }

                if (op is IObjectCreationOperation { Constructor: { } ctor } &&
                    (ConstructorHasSpecRequires(ctor) || CrossAssemblyContractCache.HasRequires(compilation, ctor)))
                {
                    return true;
                }

                if (op is IBinaryOperation { OperatorKind: BinaryOperatorKind.Divide or BinaryOperatorKind.Remainder })
                {
                    return true;
                }

                // Integer arithmetic that must not overflow (the default) carries an overflow obligation.
                if (op is IBinaryOperation { OperatorKind: BinaryOperatorKind.Add or BinaryOperatorKind.Subtract or BinaryOperatorKind.Multiply } arith &&
                    (CfgSsaLowerer.TryGetFixedIntegralRange(arith.Type, out _) || CfgSsaLowerer.IsNativeInteger(arith.Type)) && CfgSsaLowerer.RequiresNoOverflow(method))
                {
                    return true;
                }

                if (op is IWithOperation withOp && withOp.Type is not null &&
                    SmtTypeSystem.HasAnyNonDefaultImmutableArray(withOp.Type, nonDefaultImmutableArrays))
                {
                    return true;
                }

                if (op is IInvocationOperation inv)
                {
                    var ct = inv.TargetMethod.ContainingType;

                    if (ct?.ToDisplayString() == VerifiableSymbolHelpers.SpecTypeName)
                    {
                        return true;
                    }

                    if (inv.TargetMethod.Name == "From" && ct is not null &&
                        SmtTypeSystem.TryGetConstrainedUnderlying(ct, out _))
                    {
                        return true;
                    }

                    if (CfgSsaLowerer.MethodHasSpecRequires(compilation, inv.TargetMethod))
                    {
                        return true;
                    }

                    if (inv.TargetMethod.Parameters.Any(p =>
                        IsClosedEnumType(p.Type, closedEnums) ||
                        VerifiableSymbolHelpers.IsNonDefaultParameter(p, nonDefaultImmutableArrays)))
                    {
                        return true;
                    }

                    if (CanThrow(inv.TargetMethod))
                    {
                        return true;
                    }
                }

                // A framework operator or conversion that can throw (DateTime + TimeSpan, decimal / decimal, (int)decimal).
                if (op switch
                {
                    IBinaryOperation binOp => binOp.OperatorMethod,
                    IUnaryOperation unOp => unOp.OperatorMethod,
                    IConversionOperation convOp2 => convOp2.OperatorMethod,
                    ICompoundAssignmentOperation compound => compound.OperatorMethod,
                    IIncrementOrDecrementOperation incDec => incDec.OperatorMethod,
                    IObjectCreationOperation creation => creation.Constructor,
                    _ => null
                } is { } operatorMethod && CanThrow(operatorMethod))
                {
                    return true;
                }

                if (op is IPropertyReferenceOperation pr && (pr.Property.IsIndexer || CanThrow(pr.Property)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// A framework member the manifest says can throw (its throws carry the obligations the lowerer emits), or one it does
    /// not list, which the gatekeeper refuses anyway (#131). The manifest, not a list of names, decides.
    /// </summary>
    private static bool CanThrow(ISymbol member) =>
        Bcl.BclTrust.IsFrameworkMember(member) && (Bcl.BclManifest.Find(member) is not { } entry || entry.Throws.Length > 0);

    // Syntax only: this is a severity hint, so a name match is close enough.
    private static bool ConstructorHasSpecRequires(IMethodSymbol ctor) =>
        ctor.DeclaringSyntaxReferences.Any(r => r.GetSyntax()
            .DescendantNodes()
            .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>()
            .Any(inv => inv.Expression is Microsoft.CodeAnalysis.CSharp.Syntax.MemberAccessExpressionSyntax
            {
                Expression: Microsoft.CodeAnalysis.CSharp.Syntax.IdentifierNameSyntax { Identifier.ValueText: "Spec" },
                Name.Identifier.ValueText: "Requires" or "RequiresWhen"
            }));

    private static bool IsClosedEnumType(ITypeSymbol type, bool closedEnums)
    {
        if (type is INamedTypeSymbol nullable &&
            nullable.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T &&
            nullable.TypeArguments.Length == 1)
        {
            type = nullable.TypeArguments[0];
        }

        if (type is not INamedTypeSymbol nt || nt.TypeKind != TypeKind.Enum)
        {
            return false;
        }

        if (nt.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.FlagsAttribute"))
        {
            return false;
        }

        return closedEnums || VerifiableSymbolHelpers.HasAttribute(nt, VerifiableSymbolHelpers.VerifiableAttr);
    }

    private static bool IsResultWithInvariantPayload(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named &&
            named.OriginalDefinition.ToDisplayString() == "Verifiable.Contracts.Result<T, TError>")
        {
            return SmtTypeSystem.HasAnyInvariants(named.TypeArguments[0]);
        }
        return false;
    }

    private static string FormatCounterexampleSummary(
        ProofObligation ob,
        IReadOnlyDictionary<string, string> model,
        string? evaluatedResult = null)
    {
        var bindings = new List<string>();
        foreach (var (paramName, smtName) in ob.TrackedParameters)
        {
            if (model.TryGetValue(smtName, out var val))
            {
                bindings.Add($"{paramName} = {val}");
            }
        }

        if (bindings.Count == 0)
        {
            foreach (var kv in model.Where(k =>
                !k.Key.StartsWith("ssa_", StringComparison.Ordinal) && k.Key != CfgSsaLowerer.NativeIs64 &&
                !k.Key.StartsWith(SmtCounterexampleAnalyzer.EvalKeyPrefix, StringComparison.Ordinal)).Take(4))
            {
                bindings.Add($"{kv.Key} = {kv.Value}");
            }
        }

        // An AnyCPU assembly runs in a 32-bit or a 64-bit process; a counterexample about nint holds in one of them (#194).
        if (model.TryGetValue(CfgSsaLowerer.NativeIs64, out var is64) && is64 is "true" or "false")
        {
            bindings.Add($"in a {(is64 == "true" ? "64" : "32")}-bit process");
        }

        if (!string.IsNullOrWhiteSpace(evaluatedResult) &&
            !bindings.Any(b => b.StartsWith("result =", StringComparison.Ordinal)))
        {
            bindings.Add($"result = {evaluatedResult}");
        }

        return bindings.Count > 0
            ? string.Join("\n    ", bindings)
            : "(solver found a violating assignment)";
    }

    private static string OneLine(string text) =>
        text.Replace("\n    ", ", ").Replace('\r', ' ').Replace('\n', ' ');

    private static string FormatKindLabel(string obligationKind) => obligationKind switch
    {
        "Precondition" => "callee precondition",
        "Postcondition" => "postcondition",
        "TypeInvariant" => "type invariant",
        "Overflow" => "checked arithmetic check",
        "DivisionByZero" => "division-by-zero check",
        "CollectionBounds" => "collection bounds check",
        "LoopInvariantEntry" => "loop invariant on entry",
        "LoopInvariantStep" => "loop invariant preservation",
        "LoopDecreasesEntry" => "loop termination measure on entry",
        "LoopDecreasesStep" => "loop termination decrease check",
        "RecursionDecreases" => "recursion termination check",
        "SwitchExpressionException" => "switch expression coverage check",
        _ => "contract obligation"
    };

    /// <summary>The <c>Fix:</c> line for a failed obligation; for an overflow it names the range of the type involved.</summary>
    internal static string GetFixHint(ProofObligation ob) =>
        ob.Kind == "Overflow" ? OverflowFixHint(ob.ContractText) : GetFixHint(ob.Kind);

    private static string OverflowFixHint(string contractText)
    {
        if (contractText.StartsWith("decimal ", StringComparison.Ordinal) ||
            contractText.IndexOf("decimal.MinValue", StringComparison.Ordinal) >= 0)
        {
            return "Fix: Bound the inputs with Spec.Requires(...) or a [TypeAlias<decimal>] so the result stays within decimal.MinValue..decimal.MaxValue; decimal arithmetic throws OverflowException even in unchecked code.";
        }

        if (contractText.IndexOf("Conversion of", StringComparison.Ordinal) >= 0 ||
            contractText.IndexOf("cast to", StringComparison.Ordinal) >= 0 ||
            contractText.IndexOf("conversion to", StringComparison.Ordinal) >= 0)
        {
            return "Fix: Bound the value with Spec.Requires(...) or a [TypeAlias<T>] so it fits in the target type's range before converting it.";
        }

        return "Fix: Bound the inputs with Spec.Requires(...) or a [TypeAlias<T>] so the result stays within the range of its type (for integers, unchecked(...) or [UncheckedArithmetic] where wrapping is intended).";
    }

    private const string UndecidedHint =
        "Simplify the contract, add `Spec.LoopInvariant` or `Spec.Decreases` annotations, or factor complex steps into helper lemmas.";

    /// <summary>
    /// What to try when Z3 could not decide an obligation. When the query goes through decimal arithmetic that may round
    /// (a product, quotient or sum the prover cannot show exact) or through <c>decimal.Round</c>, the usual causes are
    /// inputs without bounds and long chains of rounded steps, so the hint says how to remove them (#228).
    /// </summary>
    internal static string UndecidedFixHint(ProofObligation ob)
    {
        if (IsSizeLimitObligation(ob))
        {
            return SizeLimitHint;
        }

        return InvolvesDecimalRounding(ob.GoalTerm) || InvolvesDecimalRounding(ob.PathCondition) || InvolvesDecimalRounding(ob.ScriptPreamble)
            ? "This proof goes through decimal arithmetic that rounds. Bound each decimal input on both sides with " +
              "`Spec.Requires` (or the type's `IsValid`), say how many places money amounts have (`decimal.Round(x, 2) == x`), " +
              "round intermediate results with `decimal.Round(..., 2)`, or move a step into a helper with its own " +
              "`Spec.Ensures`. See \"Formulas over money\" in docs/guides/numbers.md."
            : UndecidedHint;
    }

    /// <summary>The hint for an undecided size-limit obligation (#272): Z3 cannot build a string that long to refute it.</summary>
    private const string SizeLimitHint =
        "The result may be longer than a .NET string or array can be, but Z3 cannot build a value that long to show it. " +
        "Bound the lengths it is built from with `Spec.Requires` (for example `s.Length <= 1000`), or check them with an `if`. " +
        "See \"Length limits\" in docs/guides/strings.md.";

    /// <summary>Whether <paramref name="ob"/> is the obligation that a string or <c>ImmutableArray</c> is within the CLR's size limit (#272).</summary>
    internal static bool IsSizeLimitObligation(ProofObligation ob) =>
        ob.ContractText.Contains(CfgSsaLowerer.StringLimitMarker, StringComparison.Ordinal) ||
        ob.ContractText.Contains(CfgSsaLowerer.ArrayLimitMarker, StringComparison.Ordinal);

    /// <summary>Whether an SMT text mentions a rounded decimal result or a <c>decimal.Round</c> (see CfgSsaLowerer.Floats.cs).</summary>
    internal static bool InvolvesDecimalRounding(string? smt) =>
        smt is not null &&
        (smt.Contains("dec-rnd-", StringComparison.Ordinal) || smt.Contains("(ver-dec-", StringComparison.Ordinal) ||
         smt.Contains("rnd_k_", StringComparison.Ordinal));

    private static string GetFixHint(string obligationKind) => obligationKind switch
    {
        "Precondition" => "Fix: Add a Spec.Requires(...) precondition or an 'if' guard proving the callee precondition holds along this path.",
        "Postcondition" => "Fix: Strengthen Spec.Requires(...) preconditions or correct the return value to satisfy Spec.Ensures(...).",
        "TypeInvariant" => "Fix: Ensure all fields and [Invariant] / IsValid checks of the returned/constructed type hold under all input paths.",
        "CollectionBounds" => "Fix: Guard collection access with ContainsKey / index bounds check or strengthen [Invariant] / Spec.Requires.",
        "LoopInvariantEntry" => "Fix: Ensure Spec.LoopInvariant(...) holds immediately before entering the loop.",
        "LoopInvariantStep" => "Fix: Strengthen Spec.LoopInvariant(...) or update the loop body so the invariant is preserved on every iteration.",
        "LoopDecreasesEntry" or "LoopDecreasesStep" => "Fix: Ensure Spec.Decreases(...) stays non-negative and strictly decreases on every iteration.",
        "RecursionDecreases" => "Fix: Make the Spec.Decreases(...) measure of the method non-negative and strictly smaller at every recursive call, or guard the call so it cannot happen when it is not.",
        "SwitchExpressionException" => "Fix: Add an arm for the missing values (a `_ => ...` arm, or one that handles each case) so the switch expression cannot throw SwitchExpressionException.",
        _ => "Fix: Strengthen preconditions or fix the implementation so the contract holds on all paths."
    };

    /// <summary>
    /// Reads <c>VerifiableScope</c>: a <c>;</c>- or <c>,</c>-separated list of <c>Type</c> or <c>Type.Method</c>
    /// names (simple or namespace-qualified). Null means every method is checked.
    /// </summary>
    internal static IReadOnlyList<string>? ParseScope(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var parts = raw!.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToList();
        return parts.Count == 0 ? null : parts;
    }

    /// <summary>True when <paramref name="method"/> or its containing type is named in <paramref name="scope"/>.</summary>
    internal static bool InScope(IMethodSymbol method, IReadOnlyList<string> scope)
    {
        var type = method.ContainingType;
        if (type is null) return false;
        var simpleType = type.Name;
        var fullType = type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
        var memberName = method.MethodKind == MethodKind.PropertyGet || method.MethodKind == MethodKind.PropertySet
            ? (method.AssociatedSymbol?.Name ?? method.Name)
            : method.MethodKind == MethodKind.Constructor ? simpleType : method.Name;
        foreach (var s in scope)
        {
            if (s == simpleType || s == fullType ||
                s == simpleType + "." + memberName || s == fullType + "." + memberName)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Structured facts about a proof obligation, attached to its diagnostic so tools (such as
    /// <c>verifiable-query check --format json</c>) can report it without parsing the Elm text.
    /// Keys: <c>Symbol</c>, <c>ObligationKind</c>, <c>Contract</c>, <c>Reason</c>, <c>Counterexample</c>
    /// (a JSON object of parameter to value), <c>Fix</c>.
    /// </summary>
    internal static ImmutableDictionary<string, string?> BuildAgentProperties(
        IMethodSymbol method,
        ProofObligation ob,
        string fixHint,
        string? counterexampleJson)
    {
        var props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
        props["Symbol"] = $"{method.ContainingType?.Name}.{method.Name}";
        props["ObligationKind"] = ob.Kind;
        var clause = ClauseIds.ForLocation(ob.ContractLocation) ?? ClauseIds.ForLocation(ob.Location);
        if (clause is not null) props["Clause"] = clause;
        props["Contract"] = ob.ContractText;
        if (!string.IsNullOrWhiteSpace(ob.Reason)) props["Reason"] = ob.Reason!.Trim();
        if (counterexampleJson is not null) props["Counterexample"] = counterexampleJson;
        props["Fix"] = fixHint;
        return props.ToImmutable();
    }

    private static string BuildCounterexampleJson(ProofObligation ob, SmtQueryResult result)
    {
        var cePairs = new List<string>();
        foreach (var (paramName, smtName) in ob.TrackedParameters)
        {
            if (result.Model.TryGetValue(smtName, out var val))
            {
                cePairs.Add($"{JsonString(paramName)}:{JsonString(val)}");
            }
        }
        return "{" + string.Join(",", cePairs) + "}";
    }

    private static string BuildAgentJsonBlock(
        IMethodSymbol method,
        ProofObligation ob,
        SmtQueryResult result,
        string fixHint)
    {
        var cePairs = new List<string>();
        foreach (var (paramName, smtName) in ob.TrackedParameters)
        {
            if (result.Model.TryGetValue(smtName, out var val))
            {
                cePairs.Add($"{JsonString(paramName)}:{JsonString(val)}");
            }
        }

        var symbol = $"{method.ContainingType?.Name}.{method.Name}";
        var shortHash = result.QueryHash.Length >= 12 ? result.QueryHash.Substring(0, 12) : result.QueryHash;
        var reasonPart = !string.IsNullOrWhiteSpace(ob.Reason)
            ? $",\"reason\":{JsonString(ob.Reason!.Trim())}"
            : string.Empty;
        var json =
            $"{{\"rule\":\"VER102\",\"symbol\":{JsonString(symbol)},\"kind\":{JsonString(ob.Kind)},\"contract\":{JsonString(ob.ContractText)}{reasonPart},\"counterexample\":{{{string.Join(",", cePairs)}}},\"smtHash\":{JsonString(shortHash)},\"fix\":{JsonString(fixHint)}}}";
        return $"<verifiable-counterexample>{json}</verifiable-counterexample>";
    }

    private static string JsonString(string text)
    {
        var sb = new StringBuilder(text.Length + 4);
        sb.Append('"');
        foreach (var ch in text)
        {
            switch (ch)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\r': sb.Append("\\r"); break;
                case '\n': sb.Append("\\n"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (ch < 32) sb.Append("\\u").Append(((int)ch).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                    else sb.Append(ch);
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }
}
