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
public sealed partial class VerifiableSmtAnalyzer : DiagnosticAnalyzer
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
            var options = SmtBuildOptions.Read(compilationCtx.Options.AnalyzerConfigOptionsProvider.GlobalOptions, _queryScope, Environment.GetEnvironmentVariable("VERIFIABLE_AGENT"));
            var typeChecks = new TypeRuleChecks(compilationCtx.Compilation, options.Scope, options.ClosedEnums, options.NonDefaultImmutableArrays, options.Z3Path, options.CacheDir, options.CacheOnly);

            // A type whose own rules admit no value: every proof that assumes one passes for nothing (#79).
            compilationCtx.RegisterSymbolAction(
                symCtx =>
                {
                    Z3SolverRunner.SetMemoryBudget(options.ObligationMemoryMb);
                    typeChecks.Report(symCtx);
                },
                SymbolKind.NamedType);

            // An [Invariant] over the items of a view of memory holds only until the array under it changes (#323).
            compilationCtx.RegisterSymbolAction(InvariantViewCheck.Report, SymbolKind.NamedType);

            var settings = new CageEntrySettings(options.ClosedEnums, options.NonDefaultImmutableArrays);
            compilationCtx.RegisterSymbolAction(symCtx => UnsetStorage.Report(symCtx, settings), SymbolKind.Field, SymbolKind.Property);
            compilationCtx.RegisterSymbolAction(symCtx => UnsetStorage.ReportInherited(symCtx, settings), SymbolKind.NamedType);
            compilationCtx.RegisterSymbolAction(symCtx => UnsetStorage.ReportOrder(symCtx, settings), SymbolKind.NamedType);

            // One prover per compilation: what it remembers is per compilation, not shared between compilations.
            var prover = new MethodProver(options, typeChecks);
            compilationCtx.RegisterOperationBlockAction(prover.Analyze);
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
        SmtBuildOptions options,
        bool nonDefaultImmArr,
        string? sourceFilePath,
        TypeRuleChecks typeChecks)
    {
        var body = opCtx.OperationBlocks.FirstOrDefault(IsLoweredBlock);
        if (body is null) return;

        var lowerer = new CfgSsaLowerer(opCtx.Compilation, method, closedEnums: options.ClosedEnums, nonDefaultImmutableArrays: nonDefaultImmArr);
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

        new VacuityCheck(opCtx, method, options, nonDefaultImmArr, sourceFilePath, typeChecks).CheckEntry(lowerer);
    }

    /// <summary>
    /// The one-answer check (requirement R5, build option <c>VerifiableRequireOneAnswer</c>): an unmarked method whose
    /// contract allows two different results is <c>VER410</c>; one Z3 could not decide is <c>VER411</c>.
    /// </summary>
    private static void ReportOneAnswer(
        OperationBlockAnalysisContext opCtx,
        IMethodSymbol method,
        SmtBuildOptions options)
    {
        var outcome = OneAnswerCheck.Check(opCtx.Compilation, method, options.Z3Path, OneAnswerTimeoutMs, options.ClosedEnums, options.NonDefaultImmutableArrays, options.CacheDir, opCtx.CancellationToken, options.CacheOnly);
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
        SmtBuildOptions options,
        bool nonDefaultImmArr,
        string? sourceFilePath,
        TypeRuleChecks? typeChecks = null)
    {
        private CfgSsaLowerer? _tracking;
        private List<ProofObligation>? _trackedObligations;

        private string Display => $"{method.ContainingType?.Name}.{method.Name}";

        /// <summary>Descriptions of the checks Z3 could not decide.</summary>
        public List<string> Undecided { get; } = new();

        /// <summary>Runs one premise check with the short timeout. A script that uses up its work budget is remembered and not retried.</summary>
        public (SmtStatus Status, bool CacheMiss) RunCore(string script) =>
            RunPremiseCheckCore(script, options.Z3Path, sourceFilePath, options.CacheDir, opCtx.CancellationToken, options.CacheOnly);

        /// <summary>Runs one premise check with the short timeout. A script that uses up its work budget is remembered and not retried.</summary>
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
                else if (verdict == GuaranteeVerdict.Undecided && !options.CacheOnly)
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
                closedEnums: options.ClosedEnums,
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
                closedEnums: options.ClosedEnums,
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
            VerifiableSmtAnalyzer.ExplainConflict(namedScript, _tracking!.Premises, options.Z3Path, sourceFilePath, opCtx.CancellationToken, options.CacheOnly);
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

    /// <summary>Runs one premise check with the short timeout. A script that uses up its work budget is remembered and not retried (unless skipped in cache-only mode).</summary>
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
        SmtQueryResult Ask(string question) =>
            Z3SolverRunner.Execute(question, msbuildZ3Path, sourceFilePath, timeoutMs: PremiseCheckTimeoutMs, rlimit: PremiseCheckResourceLimit, cacheDirectory: cacheDirectory, cancellationToken: cancellationToken, cacheOnly: cacheOnly);

        var result = Ask(script);
        if (IsUndecided(result) && !SpentItsWork(result)) result = Ask(script);
        if (IsUndecided(result))
        {
            var witness = PremiseWitness.Narrowed(script).Select(Ask).FirstOrDefault(r => r.CacheMiss || r.Status == SmtStatus.Sat);
            if (witness is null)
            {
                if (SpentItsWork(result)) UndecidedPremiseChecks.TryAdd(key, 0);
            }
            else
            {
                result = witness;
            }
        }

        return (result.CacheMiss ? SmtStatus.Unknown : result.Status, result.CacheMiss);
    }

    private static bool IsUndecided(SmtQueryResult result) =>
        !result.CacheMiss && result.Status != SmtStatus.SolverUnavailable && VacuityKernel.CheckUndecided(result.Status);

    /// <summary>
    /// Whether Z3 gave up because its work budget ran out, which it would do again. When the clock ran out instead (a busy
    /// machine, or Z3 slow to start), the same question may well get an answer, so it is asked again and not remembered.
    /// </summary>
    internal static bool SpentItsWork(SmtQueryResult result) => result.RlimitCount >= PremiseCheckResourceLimit;

    /// <summary>Runs one premise check with the short timeout. A script that uses up its work budget is remembered and not retried.</summary>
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

    /// <summary>An implementation asks more of its callers than the interface's method does, which a caller through the interface cannot know.</summary>
    private static Diagnostic NarrowedInterfaceMethodError(IMethodSymbol method, IMethodSymbol promised)
    {
        var display = $"{method.ContainingType?.Name}.{method.Name}";
        var promisedDisplay = $"{promised.ContainingType.Name}.{promised.Name}";
        var loc = method.Locations.FirstOrDefault(l => l.IsInSource) ?? Location.None;
        var elm = ElmDiagnosticFormatter.Format(
            "PRECONDITION THE INTERFACE DOES NOT HAVE",
            loc,
            $"`{display}` implements `{promisedDisplay}` and has a `Spec.Requires` of its own.",
            explanation: "Code that calls the interface's method proves only what the interface asks for, so it could break this precondition.",
            fixHint: $"Move the `Spec.Requires` to `{promisedDisplay}`, or handle every value here. A `Spec.Ensures` of its own is fine.",
            summary: $"{display} implements {promisedDisplay} and may not have a Spec.Requires of its own. Move it to the interface's method.");
        return Diagnostic.Create(VerifiableDescriptors.InvalidContractExpression, loc, elm);
    }

    /// <summary>This project's settings let the prover assume more of a parameter than the project that declares the interface gives.</summary>
    private static Diagnostic InterfaceOfAnotherProjectError(IMethodSymbol method, IMethodSymbol promised)
    {
        var display = $"{method.ContainingType?.Name}.{method.Name}";
        var promisedDisplay = $"{promised.ContainingType.Name}.{promised.Name}";
        var loc = method.Locations.FirstOrDefault(l => l.IsInSource) ?? Location.None;
        var elm = ElmDiagnosticFormatter.Format(
            "INTERFACE OF A PROJECT WITH OTHER SETTINGS",
            loc,
            $"`{display}` implements `{promisedDisplay}` of another project, and this project assumes more of its parameters.",
            explanation: "`VerifiableClosedEnums` and `VerifiableNonDefaultImmutableArrays` are checked where a value is passed. The other project may pass a value that breaks them.",
            fixHint: "Turn the setting off in this project, or implement the interface in a project that does not use it.",
            summary: $"{display} implements {promisedDisplay} of another project, which does not check VerifiableClosedEnums or VerifiableNonDefaultImmutableArrays.");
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
    /// A method with no contracts whose code cannot be translated. It was not checked, so it is an error (#250): a caller
    /// anywhere is proved as if each call returns normally with a value of the declared type.
    /// </summary>
    private static Diagnostic UncheckedMethodError(IMethodSymbol method, (string Contract, Location Location, string Error) err)
    {
        if (err.Error.StartsWith(CfgSsaLowerer.RuleMarker, StringComparison.Ordinal))
        {
            return LoweringRuleError(method, err);
        }

        var display = $"{method.ContainingType?.Name}.{method.Name}";
        var elm = ElmDiagnosticFormatter.Format(
            "METHOD NOT CHECKED",
            err.Location,
            $"`{display}` has no contracts, but its code could not be translated into SMT, so it was not checked: it may throw, or return a value its type does not promise (null, for example).",
            explanation: $"Reason: {err.Error}\n" + NotCheckedWhy,
            fixHint: "Rewrite the code using supported deterministic C# expressions, or move it out of verified code and mark the method `[Unverifiable]` (verified code then cannot call it).",
            summary: $"{display} was not checked ({OneLine(err.Error).TrimEnd('.')}). Rewrite it with supported code, or mark it [Unverifiable].");
        return Diagnostic.Create(VerifiableDescriptors.InvalidContractExpression, err.Location, elm);
    }

    internal const string NotCheckedWhy =
        "Every caller of a [Verifiable] method, in this assembly or another, is proved as if the call returns normally with a value of its declared type. A method that was not checked has not earned that, and a call can be reached in ways no search of the source finds, so a method that was not checked fails the build.";

    /// <summary>Whether the method of <paramref name="blocks"/> states a contract (a <c>Spec</c> call in its own code).</summary>
    private static bool HasContracts(ImmutableArray<IOperation> blocks) =>
        blocks.Any(b => b.DescendantsAndSelf().Any(op =>
            op is IInvocationOperation inv && string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(inv.TargetMethod.ContainingType), VerifiableSymbolHelpers.SpecTypeName, StringComparison.Ordinal)));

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
