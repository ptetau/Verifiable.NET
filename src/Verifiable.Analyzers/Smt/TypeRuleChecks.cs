using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Core;
using Verifiable.Shared;

namespace Verifiable.Analyzers.Smt;

/// <summary>What Z3 said about a type's rules: can some value satisfy them all, and if not, which rules clash.</summary>
internal sealed record TypeRuleOutcome(SmtStatus Status, IReadOnlyList<string> Conflict, bool CacheMiss = false);

/// <summary>
/// Checks, once per type and compilation, that some value satisfies all the rules a type declares (<c>IsValid</c> of a
/// <c>[TypeAlias]</c> or <c>[Refined]</c> type, its <c>[Invariant]</c> members, and the rules of its fields' types).
/// If none does, every proof that assumes a value of the type passes for nothing (#79). Reported as <c>VER105</c> at the
/// type, or <c>VER106</c> when Z3 cannot decide.
/// </summary>
internal sealed class TypeRuleChecks
{
    /// <summary>How deep <see cref="CoversMethod"/> looks through field types.</summary>
    private const int MaxFieldDepth = 3;

    private readonly Compilation _compilation;
    private readonly IReadOnlyList<string>? _scope;
    private readonly bool _closedEnums;
    private readonly bool _nonDefaultImmutableArrays;
    private readonly string? _z3Path;
    private readonly string? _cacheDirectory;
    private readonly bool _cacheOnly;
    private readonly ConcurrentDictionary<ITypeSymbol, TypeRuleOutcome?> _outcomes = new(SymbolEqualityComparer.Default);

    public TypeRuleChecks(
        Compilation compilation,
        IReadOnlyList<string>? scope,
        bool closedEnums,
        bool nonDefaultImmutableArrays,
        string? z3Path,
        string? cacheDirectory = null,
        bool cacheOnly = false)
    {
        _compilation = compilation;
        _scope = scope;
        _closedEnums = closedEnums;
        _nonDefaultImmutableArrays = nonDefaultImmutableArrays;
        _z3Path = z3Path;
        _cacheDirectory = cacheDirectory;
        _cacheOnly = cacheOnly;
    }

    /// <summary>
    /// Whether the type is checked here: declared in this compilation's own source, it declares rules of its own, and
    /// it is neither <c>[Unverifiable]</c> nor only a <c>[VerifiableCandidate]</c>. A type's rules are assumed by every
    /// <c>[Verifiable]</c> method that uses it, so a type need not be <c>[Verifiable]</c> itself to be checked.
    /// </summary>
    public bool IsChecked(INamedTypeSymbol type)
    {
        if (!SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, _compilation.Assembly) ||
            type.IsImplicitlyDeclared ||
            !type.Locations.Any(IsAuthorSource) ||
            !DeclaresRules(type) ||
            OptedOut(type))
        {
            return false;
        }

        return _scope is null || _scope.Contains(type.Name) ||
               _scope.Contains(type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat));
    }

    /// <summary>The outcome of the type's check, or <see langword="null"/> when it is not checked.</summary>
    public TypeRuleOutcome? Outcome(INamedTypeSymbol type, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsChecked(type)) return null;
        if (_outcomes.TryGetValue(type, out var cached)) return cached;

        var computed = Compute(type, cancellationToken);
        if (computed is { CacheMiss: true })
        {
            return computed;
        }

        return _outcomes.GetOrAdd(type, computed);
    }

    /// <summary>
    /// Whether the method's contradiction is already reported at a type: its receiver's or a parameter's type, or a field
    /// type inside one, admits no value. Only a <c>[Verifiable]</c> type counts: the suppression audit (VER107) watches
    /// the files of <c>[Verifiable]</c> code, so a report at any other type could be switched off unseen, and the
    /// methods that rely on it are then reported as well.
    /// </summary>
    public bool CoversMethod(IMethodSymbol method, CancellationToken cancellationToken = default)
    {
        var visited = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        if (!method.IsStatic && method.ContainingType is { } receiver && Covers(receiver, 0, visited, cancellationToken)) return true;
        return method.Parameters.Any(p => Covers(p.Type, 0, visited, cancellationToken));
    }

    /// <summary>Reports <c>VER105</c> / <c>VER106</c> at a type whose rules admit no value (or that Z3 cannot decide).</summary>
    public void Report(SymbolAnalysisContext ctx)
    {
        if (ctx.Symbol is not INamedTypeSymbol type || Outcome(type, ctx.CancellationToken) is not { } outcome) return;
        if (outcome.CacheMiss) return;

        var location = type.Locations.FirstOrDefault(IsAuthorSource) ?? Location.None;
        var display = type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        if (ProofKernel.PremisesContradict(outcome.Status))
        {
            // A field whose type admits no value is reported at that type; the types built from it are not reported again.
            // Only a [Verifiable] field type counts, as in CoversMethod: a report at any other type is in a file the
            // suppression audit (VER107) does not watch, so it could be switched off unseen (#146).
            if (FieldTypes(type).Any(f => f is INamedTypeSymbol nf && !SymbolEqualityComparer.Default.Equals(nf, type) &&
                                          IsVerifiableType(nf) &&
                                          Outcome(nf, ctx.CancellationToken) is { CacheMiss: false, Status: SmtStatus.Unsat }))
            {
                return;
            }

            var conflict = outcome.Conflict.Count > 0
                ? "These rules cannot all hold at once:\n    - " + string.Join("\n    - ", outcome.Conflict)
                : "Z3 could not narrow the conflict down to named rules.";
            var elm = ElmDiagnosticFormatter.Format(
                "CONTRADICTORY PREMISES",
                location,
                $"No value of `{display}` satisfies all its rules, so every proof that assumes one, true or false, passes for nothing. Those proofs have been rejected.",
                explanation: conflict,
                fixHint: "Fix: Correct the conflicting rules (`IsValid` of a `[TypeAlias<T>]` / `[Refined<T>]` type, its `[Invariant]` members, or the rules of its fields' types) so that at least one value satisfies them all.",
                summary: $"No value of {display} satisfies all its rules, so proofs about it are vacuous" +
                         (outcome.Conflict.Count > 0 ? ": " + OneLine(string.Join("; ", outcome.Conflict)) : "."));
            ctx.ReportDiagnostic(Diagnostic.Create(VerifiableDescriptors.ContradictoryPremises, location, elm));
        }
        else if (outcome.Status != SmtStatus.SolverUnavailable && VacuityKernel.CheckUndecided(outcome.Status))
        {
            var elm = ElmDiagnosticFormatter.Format(
                "VACUITY CHECK UNDECIDED",
                location,
                $"Z3 could not decide, within its fixed work budget, whether any value of `{display}` satisfies all its rules. If none does, every proof that assumes one is vacuous.",
                fixHint: "Fix: Simplify the type's rules (`IsValid`, `[Invariant]`), especially non-linear arithmetic and quantifiers.",
                summary: $"Could not check that some value of {display} satisfies all its rules, so proofs about it may be vacuous: simplify its rules.");
            ctx.ReportDiagnostic(Diagnostic.Create(VerifiableDescriptors.VacuityCheckUndecided, location, elm));
        }
    }

    /// <summary>
    /// Whether <paramref name="type"/> is <c>[Verifiable]</c>, of any assembly: no record is read, so another assembly's is
    /// <see cref="TrustClass.Unrecorded"/>. It decides where a contradiction is reported, not what is relied on.
    /// </summary>
    private bool IsVerifiableType(INamedTypeSymbol type) =>
        TrustContext.ForBuild(_compilation.Assembly, isRecorded: static (_, _) => false).Classify(type) switch
        {
            TrustClass.ProvedHere or TrustClass.Unrecorded => true,
            TrustClass.CompilerWritten or TrustClass.ProvedElsewhere or TrustClass.Axiom or TrustClass.ModelledFramework => false,
            TrustClass.UnlistedDotNet or TrustClass.NoBody or TrustClass.Unproved => false,
            var other => throw new InvalidOperationException($"Unhandled {nameof(TrustClass)} '{other}'."),
        };

    private bool Covers(ITypeSymbol type, int depth, HashSet<ITypeSymbol> visited, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (type is INamedTypeSymbol { IsGenericType: true } nullable &&
            nullable.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            type = nullable.TypeArguments[0];
        }

        if (depth > MaxFieldDepth || type is not INamedTypeSymbol named || !visited.Add(named)) return false;
        if (IsVerifiableType(named) &&
            Outcome(named, cancellationToken) is { CacheMiss: false, Status: SmtStatus.Unsat })
        {
            return true;
        }

        return FieldTypes(named).Any(f => Covers(f, depth + 1, visited, cancellationToken));
    }

    private TypeRuleOutcome? Compute(INamedTypeSymbol type, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var anchor = type.GetMembers().OfType<IMethodSymbol>()
                         .FirstOrDefault(m => m.MethodKind is MethodKind.Ordinary or MethodKind.PropertyGet) ??
                     type.InstanceConstructors.FirstOrDefault();
        if (anchor is null) return null;

        var location = type.Locations.FirstOrDefault(IsAuthorSource) ?? Location.None;
        var sourceFile = location.SourceTree?.FilePath;
        try
        {
            var lowerer = new CfgSsaLowerer(_compilation, anchor, closedEnums: _closedEnums, nonDefaultImmutableArrays: _nonDefaultImmutableArrays);
            var script = lowerer.TypeRulePremises(type, location, out var userRules);

            // A rule that cannot be translated is reported where it is used (VER101); nothing is said about it here.
            if (userRules == 0 || lowerer.Errors.Count > 0) return null;

            var (status, cacheMiss) = VerifiableSmtAnalyzer.RunPremiseCheckCore(script, _z3Path, sourceFile, _cacheDirectory, cancellationToken, _cacheOnly);
            if (cacheMiss) return new TypeRuleOutcome(SmtStatus.Unknown, Array.Empty<string>(), CacheMiss: true);
            if (status != SmtStatus.Unsat) return new TypeRuleOutcome(status, Array.Empty<string>());

            var tracking = new CfgSsaLowerer(_compilation, anchor, trackProofPremises: true, closedEnums: _closedEnums, nonDefaultImmutableArrays: _nonDefaultImmutableArrays);
            var named = tracking.TypeRulePremises(type, location, out _);
            return new TypeRuleOutcome(status, VerifiableSmtAnalyzer.ExplainConflict(named, tracking.Premises, _z3Path, sourceFile, cancellationToken, _cacheOnly));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A type the SMT model does not cover is not checked here; methods using it are checked as usual.
            return null;
        }
    }

    /// <summary>A type declares rules when it is a <c>[TypeAlias]</c> / <c>[Refined]</c> type with <c>IsValid</c>, or declares an <c>[Invariant]</c>.</summary>
    private static bool DeclaresRules(INamedTypeSymbol type) =>
        SmtTypeSystem.TryGetIsValidMethod(type, out _) ||
        SmtTypeSystem.GetInvariantMembers(type).Any(m => SymbolEqualityComparer.Default.Equals(m.ContainingType, type));

    // Candidate code is spared these errors (warnings only), as is anything marked [Unverifiable] on the way up.
    private static bool OptedOut(ISymbol symbol) =>
        VerifiableSymbolHelpers.IsMarkedUnprovedInChain(symbol) || VerifiableSymbolHelpers.IsCandidate(symbol);

    private static bool IsAuthorSource(Location location) =>
        location.IsInSource && !VerifiableSymbolHelpers.IsVerifiableGeneratorOutput(location.SourceTree);

    private static IEnumerable<ITypeSymbol> FieldTypes(INamedTypeSymbol type) =>
        type.GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsStatic && !f.IsConst).Select(f => f.Type);

    private static string OneLine(string text) => string.Join(" ", text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()));
}
