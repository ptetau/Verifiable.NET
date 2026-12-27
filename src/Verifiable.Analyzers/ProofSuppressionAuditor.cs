using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Core;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>
/// Reports <c>VER107</c> when a project or file weakens a proof diagnostic (<c>VER101</c>-<c>VER106</c>) or any
/// other Verifiable error (every diagnostic whose descriptor's default severity is an error, such as an unfilled
/// hole <c>VER408</c> or a changed locked contract <c>VER405</c>): <c>&lt;NoWarn&gt;</c>, a ruleset, an
/// <c>.editorconfig</c> or <c>.globalconfig</c> severity, a <c>#pragma warning disable</c> or a
/// <c>[SuppressMessage]</c>; or when the <c>VerifiableScope</c> build property limits proof to some methods. Without
/// this, unproved code builds as if it were proved and nobody is told.
/// </summary>
/// <remarks>
/// Only projects that contain <c>[Verifiable]</c> code are audited, and file-level weakenings only in
/// files that declare <c>[Verifiable]</c> code, because nothing is proved anywhere else. Which severities
/// count as weakened is decided in <see cref="SuppressionKernel"/>; the gate errors it applies to are read from
/// the descriptors (<see cref="GateErrorIds"/>), so a new error ID is guarded without a change here.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ProofSuppressionAuditor : DiagnosticAnalyzer
{
    internal static readonly DiagnosticDescriptor ProofCheckWeakened = new(
        id: SuppressionKernel.AuditId,
        title: "A proof check was weakened or switched off",
        messageFormat: "{0}",
        category: "Verifiable.Audit",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    /// <summary>The MSBuild property that turns VER107 into a warning, for a project that weakens a check on purpose.</summary>
    internal const string AllowWeakenedProofsProperty = "VerifiableAllowWeakenedProofs";

    /// <summary>The MSBuild property that limits proof to the methods it names; a build that sets it is reported.</summary>
    internal const string ScopeProperty = "VerifiableScope";

    /// <summary>The diagnostic category of the proof checks VER101-VER106.</summary>
    internal const string ProofCategory = "Verifiable.SMT";

    /// <summary>
    /// Every diagnostic the Verifiable analyzers and generators can report, read from their descriptor classes, so a
    /// new descriptor is covered without editing a list.
    /// </summary>
    internal static readonly ImmutableArray<DiagnosticDescriptor> AllDescriptors =
        DescriptorsOf(typeof(VerifiableDescriptors))
            .Concat(DescriptorsOf(typeof(Verifiable.Generators.GeneratorDescriptors)))
            .Concat([ProofCheckWeakened])
            .GroupBy(d => d.Id, StringComparer.Ordinal)
            .Select(g => g.First())
            .OrderBy(d => d.Id, StringComparer.Ordinal)
            .ToImmutableArray();

    /// <summary>
    /// The gate errors outside the kernel's proof checks: every Verifiable diagnostic whose default severity is an
    /// error. Weakening one of them is reported like weakening a proof check. Warnings by design (<c>VER106</c> aside,
    /// which the kernel guards) stay the project's to tune: <c>VER101</c>'s warning form, <c>VER403</c>, <c>VER411</c>.
    /// </summary>
    internal static readonly ImmutableHashSet<string> GateErrorIds = AllDescriptors
        .Where(d => d.DefaultSeverity == DiagnosticSeverity.Error &&
                    d.Id.StartsWith("VER", StringComparison.Ordinal) &&
                    !SuppressionKernel.IsGuardedId(d.Id))
        .Select(d => d.Id)
        .ToImmutableHashSet(StringComparer.Ordinal);

    /// <summary>Every guarded ID, in report order: the kernel's proof checks and VER107, then every other gate error.</summary>
    internal static readonly ImmutableArray<string> GuardedIds = AllDescriptors
        .Select(d => d.Id)
        .Where(IsGuarded)
        .ToImmutableArray();

    private static readonly ImmutableDictionary<string, DiagnosticDescriptor> DescriptorById =
        AllDescriptors.ToImmutableDictionary(d => d.Id, StringComparer.Ordinal);

    private const string RuleNotChecked = "VER010";

    /// <summary>Whether weakening <paramref name="id"/> is reported.</summary>
    internal static bool IsGuarded(string id) => SuppressionKernel.IsGuardedId(id) || GateErrorIds.Contains(id);

    /// <summary>Whether configuring <paramref name="severity"/> for <paramref name="id"/> weakens it.</summary>
    internal static bool IsWeakening(string id, ConfiguredSeverity severity, bool allowMissingSolver) =>
        SuppressionKernel.IsGuardedId(id)
            ? SuppressionKernel.IsWeakening(id, severity, allowMissingSolver)
            : GateErrorIds.Contains(id) && SuppressionKernel.IsGateErrorWeakening(severity);

    /// <summary>Whether a <c>[SuppressMessage]</c> check ID (the ID before its first <c>:</c>) names a guarded ID.</summary>
    internal static bool SuppressMessageTargetsGuarded(string checkId) =>
        SuppressionKernel.SuppressMessageTargetsGuardedId(checkId) || GateErrorIds.Contains(IdOf(checkId));

    /// <summary>The ID a <c>[SuppressMessage]</c> check ID names: everything before its first <c>:</c>, as Roslyn reads it.</summary>
    private static string IdOf(string checkId)
    {
        var colon = checkId.IndexOf(':');
        return colon < 0 ? checkId : checkId.Substring(0, colon);
    }

    private static IEnumerable<DiagnosticDescriptor> DescriptorsOf(Type type) =>
        type.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
            .Where(f => f.FieldType == typeof(DiagnosticDescriptor))
            .Select(f => (DiagnosticDescriptor)f.GetValue(null)!);

    private static string CategoryOf(string id) =>
        DescriptorById.TryGetValue(id, out var d) ? d.Category : ProofCategory;

    private const string BulkKey = "dotnet_analyzer_diagnostic.severity";

    private const string Spirit =
        "Proof diagnostics and the other Verifiable errors (an unfilled hole, a changed locked contract, an " +
        "unverified call, ...) are errors so that code that was not proved cannot build. Lowering one hides " +
        "the result without changing it: the code still has not been proved.";

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [ProofCheckWeakened, VerifiableDescriptors.VerifiableDiagnosticSuppressed];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        // Generated-looking files are analysed too (#84): only the Verifiable generators' own output is left out, by
        // VerifiableSymbolHelpers.IsVerifiableGeneratorOutput, so hand-written code cannot skip proof by a file name or header.
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(start =>
        {
            var verifiableTrees = new ConcurrentDictionary<SyntaxTree, bool>();
            var pragmas = new ConcurrentBag<PragmaFinding>();
            var attributes = new ConcurrentBag<AttributeFinding>();

            start.RegisterSymbolAction(
                symbolCtx => CollectSymbol(symbolCtx.Symbol, verifiableTrees),
                SymbolKind.NamedType, SymbolKind.Method, SymbolKind.Property, SymbolKind.Field, SymbolKind.Event);

            start.RegisterSyntaxTreeAction(treeCtx => CollectPragmas(treeCtx.Tree, pragmas, treeCtx.CancellationToken));

            var crossingTrees = new ConcurrentDictionary<SyntaxTree, bool>();
            start.RegisterSemanticModelAction(modelCtx =>
            {
                CollectAttributes(modelCtx.SemanticModel, attributes, modelCtx.CancellationToken);

                if (CrossesIntoProvedCode(modelCtx.SemanticModel, modelCtx.CancellationToken))
                {
                    crossingTrees.TryAdd(modelCtx.SemanticModel.SyntaxTree, true);
                }
            });

            start.RegisterCompilationEndAction(endCtx =>
            {
                ReportSuppression(endCtx, crossingTrees.Keys.ToImmutableHashSet(), attributes);
                if (verifiableTrees.IsEmpty)
                {
                    return;
                }

                endCtx.Options.AnalyzerConfigOptionsProvider.GlobalOptions.TryGetValue(
                    "build_property." + AllowWeakenedProofsProperty, out var allowWeakened);
                var severity = allowWeakened == "1" || string.Equals(allowWeakened, "true", StringComparison.OrdinalIgnoreCase)
                    ? DiagnosticSeverity.Warning
                    : DiagnosticSeverity.Error;

                var audit = new Audit(
                    endCtx.Compilation, endCtx.Options.AnalyzerConfigOptionsProvider, endCtx.ReportDiagnostic,
                    new Collected(verifiableTrees.Keys.ToImmutableHashSet(), pragmas.ToList(), attributes.Where(f => f.Audited).ToList()), severity, endCtx.CancellationToken);
                audit.Run();
            });
        });
    }

    /// <summary>
    /// <c>VER110</c> (#358): reports any suppression of a Verifiable diagnostic in the whole compilation, generated files
    /// included. <c>VerifiedBuildGenerator</c> sees only the project's own source, so a generator that adds
    /// <c>[assembly: SuppressMessage]</c> would otherwise leave a positive <c>CheckedBuild</c> entry in a build that hides
    /// its errors. The diagnostic is <c>NotConfigurable</c>, so it cannot be hidden the same way, and as an error it keeps
    /// the assembly from being built.
    /// </summary>
    private static void ReportSuppression(
        CompilationAnalysisContext context, ImmutableHashSet<SyntaxTree> crossingTrees, IEnumerable<AttributeFinding> attributes)
    {
        // By the reference, not by looking a type up: a second declaration of the type makes a lookup answer null (#330).
        if (!context.Compilation.SourceModule.ReferencedAssemblySymbols.Any(CheckedCodeRules.IsContractsAssembly) &&
            !CheckedCodeRules.IsContractsAssembly(context.Compilation.Assembly))
        {
            return;
        }

        if (FirstWeakening(context.Compilation, context.Options.AnalyzerConfigOptionsProvider, attributes, context.CancellationToken, crossingTrees) is { } found)
        {
            context.ReportDiagnostic(Diagnostic.Create(VerifiableDescriptors.VerifiableDiagnosticSuppressed, Location.None, found));
        }
    }

    /// <summary>
    /// Whether this build weakens any Verifiable check the way <c>VER107</c> reports, decided from the compilation
    /// alone (for <c>VerifiedBuildGenerator</c>, which does not see analyzer results). True also when <c>VER107</c>
    /// would be reported only as a warning, or would be hidden itself.
    /// </summary>
    /// <remarks>
    /// Stricter than <c>VER107</c>, which looks only where <c>[Verifiable]</c> code is: here every file of the project
    /// (but the Verifiable generators' own output) and every <c>[SuppressMessage]</c> counts, also in a project with no
    /// <c>[Verifiable]</c> code. The generators' errors guard what the <c>CheckedBuild</c> entry vouches for too: a
    /// <c>[TypeAlias]</c> type they could not complete (<c>VER201</c>, <c>VER202</c>) can be declared anywhere (#305).
    /// </remarks>
    internal static bool WeakensAnyCheck(
        Compilation compilation, AnalyzerConfigOptionsProvider options, IEnumerable<AttributeFinding> attributes, System.Threading.CancellationToken ct) =>
        FirstWeakening(compilation, options, attributes, ct) is not null;

    /// <summary>
    /// Whether <paramref name="model"/>'s file only looks generated, has a bare <c>#pragma warning disable</c> and uses the
    /// contracts library (#330). Only a generator can ask this of the project's own source: it sees no generator's output,
    /// such as the Regex generator's, which starts with that pragma.
    /// </summary>
    internal static bool HidesContractsCode(SemanticModel model, System.Threading.CancellationToken ct)
    {
        var tree = model.SyntaxTree;
        ConcurrentBag<PragmaFinding> pragmas = [];
        CollectPragmas(tree, pragmas, ct);
        return pragmas.Any(p => p.IsBare) && IsGeneratedTree(tree, model.Compilation, ct) &&
            tree.GetRoot(ct).DescendantNodes().OfType<SimpleNameSyntax>().Any(name =>
            {
                var info = model.GetSymbolInfo(name, ct);
                return CheckedCodeRules.IsContracts(info.Symbol ?? info.CandidateSymbols.FirstOrDefault());
            });
    }

    /// <summary>Whether a file is generated, by the compiler's own view (<c>.editorconfig</c> <c>generated_code</c>), its name or its header.</summary>
    private static bool IsGeneratedTree(SyntaxTree tree, Compilation compilation, System.Threading.CancellationToken ct)
    {
        if (compilation.Options.SyntaxTreeOptionsProvider?.IsGenerated(tree, ct) == GeneratedKind.MarkedGenerated)
        {
            return true;
        }

        var name = System.IO.Path.GetFileName(tree.FilePath ?? string.Empty);
        if (name.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".g.i.cs", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".generated.cs", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".designer.cs", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return tree.GetRoot(ct).GetLeadingTrivia().Any(t => t.IsKind(SyntaxKind.SingleLineCommentTrivia) &&
            (t.ToString().Contains("<auto-generated", StringComparison.OrdinalIgnoreCase) || t.ToString().Contains("<autogenerated", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Whether the file calls, constructs or names a member or type that is proved (a crossing into proved code).</summary>
    private static bool CrossesIntoProvedCode(SemanticModel model, System.Threading.CancellationToken ct)
    {
        var tree = model.SyntaxTree;
        foreach (var node in tree.GetRoot(ct).DescendantNodes())
        {
            ct.ThrowIfCancellationRequested();
            if (node is not (IdentifierNameSyntax or BaseObjectCreationExpressionSyntax or ElementAccessExpressionSyntax))
            {
                continue;
            }

            var info = model.GetSymbolInfo(node, ct);
            var symbols = info.Symbol is null ? info.CandidateSymbols : [info.Symbol];
            if (symbols.Any(sym => VerifiableSymbolHelpers.IsProved(sym.OriginalDefinition) && !IsDeclaredIn(sym, tree)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsDeclaredIn(ISymbol symbol, SyntaxTree tree) =>
        symbol.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == tree);

    /// <summary>
    /// What <see cref="WeakensAnyCheck"/> found first, in words that name the setting, diagnostic ID and file responsible
    /// (and how many more there are), or null when nothing is weakened (#306). For the warning that tells a library's
    /// author why its build is not recorded as checked.
    /// </summary>
    internal static string? FirstWeakening(
        Compilation compilation,
        AnalyzerConfigOptionsProvider options,
        IEnumerable<AttributeFinding> attributes,
        System.Threading.CancellationToken ct,
        ImmutableHashSet<SyntaxTree>? crossingTrees = null)
    {
        var verifiableTrees = new ConcurrentDictionary<SyntaxTree, bool>();
        var pragmas = new ConcurrentBag<PragmaFinding>();
        CollectNamespace(compilation.Assembly.GlobalNamespace, verifiableTrees, ct);
        foreach (var tree in compilation.SyntaxTrees)
        {
            CollectPragmas(tree, pragmas, ct);
        }

        var auditedTrees = compilation.SyntaxTrees
            .Where(t => !VerifiableSymbolHelpers.IsVerifiableGeneratorOutput(t))
            .ToImmutableHashSet();
        if (crossingTrees is not null)
        {
            // A bare pragma covers only its own file, but several errors are reported in code that is not proved (VER008
            // on a shell caller, VER006 on a call to unverified code). So it counts in every file that is not generated.
            // In a generated file (the Regex generator writes one in each of its files) it counts only when the file holds
            // proved code or crosses into it: there it could hide an error, elsewhere it hides nothing of ours.
            pragmas = [.. pragmas.Where(p => !p.IsBare || !IsGeneratedTree(p.Tree, compilation, ct) || verifiableTrees.ContainsKey(p.Tree) || crossingTrees.Contains(p.Tree))];
        }

        var audit = new Audit(
            compilation, options, _ => { }, new Collected(auditedTrees, pragmas.ToList(), attributes.ToList()), DiagnosticSeverity.Error, ct);
        audit.Run();
        return audit.DescribeFirst();
    }

    private static void CollectNamespace(
        INamespaceOrTypeSymbol container,
        ConcurrentDictionary<SyntaxTree, bool> verifiableTrees,
        System.Threading.CancellationToken ct)
    {
        foreach (var member in container.GetMembers())
        {
            ct.ThrowIfCancellationRequested();
            if (member is INamespaceSymbol ns)
            {
                CollectNamespace(ns, verifiableTrees, ct);
            }
            else if (member is INamedTypeSymbol type)
            {
                if (type.Locations.Any(l => l.IsInSource))
                {
                    CollectSymbol(type, verifiableTrees);
                    CollectNamespace(type, verifiableTrees, ct);
                }
            }
            else if (member is IMethodSymbol or IPropertySymbol or IFieldSymbol or IEventSymbol && !member.IsImplicitlyDeclared)
            {
                CollectSymbol(member, verifiableTrees);
            }
        }
    }

    private static void CollectSymbol(ISymbol symbol, ConcurrentDictionary<SyntaxTree, bool> verifiableTrees)
    {
        if (VerifiableSymbolHelpers.IsProved(symbol) &&
            (symbol is INamedTypeSymbol || !VerifiableSymbolHelpers.IsExemptGeneratedCode(symbol)))
        {
            // A type's own diagnostics are reported at its first declaration; its members add their own files. So a
            // part that another generator adds to a [Verifiable] partial type (the Regex generator's, which starts with
            // a bare `#pragma warning disable`) is audited only if it declares a member that is analysed.
            var refs = symbol is INamedTypeSymbol
                ? symbol.DeclaringSyntaxReferences.Take(1)
                : symbol.DeclaringSyntaxReferences;
            foreach (var syntaxRef in refs)
            {
                if (!VerifiableSymbolHelpers.IsVerifiableGeneratorOutput(syntaxRef.SyntaxTree))
                {
                    verifiableTrees.TryAdd(syntaxRef.SyntaxTree, true);
                }
            }
        }
    }

    /// <summary>
    /// The <c>[SuppressMessage]</c> attributes of a file, wherever one can be written (#330): a local function, a lambda, a
    /// parameter and the like have no member of their own, so the walk is over the syntax, not the symbols. <c>VER107</c>
    /// counts those of the assembly and of declarations with proved code (<c>Audited</c>); the other checks count all.
    /// </summary>
    internal static void CollectAttributes(SemanticModel model, ConcurrentBag<AttributeFinding> attributes, System.Threading.CancellationToken ct)
    {
        foreach (var node in model.SyntaxTree.GetRoot(ct).DescendantNodes().OfType<AttributeSyntax>())
        {
            if (!TryGetSuppressedId(model, node, ct, out var checkId))
            {
                continue;
            }

            if (node.Parent is AttributeListSyntax { Parent: CompilationUnitSyntax })
            {
                attributes.Add(new AttributeFinding(checkId, node.GetLocation(), "assembly", Audited: true));
                continue;
            }

            var member = node.Ancestors().OfType<MemberDeclarationSyntax>().FirstOrDefault();
            var symbol = member is null ? null : DeclaredBy(model, member, ct);
            attributes.Add(new AttributeFinding(
                checkId, node.GetLocation(), symbol?.ToDisplayString() ?? "the top-level statements", symbol is not null && ContainsVerifiableCode(symbol)));
        }
    }

    private static ISymbol? DeclaredBy(SemanticModel model, MemberDeclarationSyntax member, System.Threading.CancellationToken ct) =>
        model.GetDeclaredSymbol(member is BaseFieldDeclarationSyntax field ? field.Declaration.Variables[0] : (SyntaxNode)member, ct);

    private static void CollectPragmas(SyntaxTree tree, ConcurrentBag<PragmaFinding> pragmas, System.Threading.CancellationToken ct)
    {
        var root = tree.GetRoot(ct);
        if (!root.ContainsDirectives)
        {
            return;
        }

        foreach (var trivia in root.DescendantTrivia(descendIntoTrivia: true))
        {
            if (trivia.GetStructure() is not PragmaWarningDirectiveTriviaSyntax pragma ||
                !pragma.DisableOrRestoreKeyword.IsKind(SyntaxKind.DisableKeyword))
            {
                continue;
            }

            var codes = pragma.ErrorCodes
                .Select(c => c is IdentifierNameSyntax name ? name.Identifier.ValueText : c.ToString().Trim())
                .ToImmutableArray();
            var text = codes.IsEmpty ? "#pragma warning disable" : "#pragma warning disable " + string.Join(", ", codes);
            pragmas.Add(new PragmaFinding(tree, pragma.GetLocation(), codes, text));
        }
    }

    /// <summary>Whether a <c>[SuppressMessage]</c> on this symbol could hide a proof diagnostic.</summary>
    private static bool ContainsVerifiableCode(ISymbol symbol)
    {
        if (VerifiableSymbolHelpers.IsProved(symbol))
        {
            return true;
        }

        return symbol is INamedTypeSymbol type && type.GetMembers().Any(ContainsVerifiableCode);
    }

    private static bool TryGetSuppressedId(SemanticModel model, AttributeSyntax attribute, System.Threading.CancellationToken ct, out string checkId)
    {
        checkId = string.Empty;
        var name = (model.GetSymbolInfo(attribute, ct).Symbol as IMethodSymbol)?.ContainingType.ToDisplayString();
        if (name is not ("System.Diagnostics.CodeAnalysis.SuppressMessageAttribute" or
                         "System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessageAttribute"))
        {
            return false;
        }

        var arguments = attribute.ArgumentList?.Arguments.Where(a => a.NameEquals is null).ToList() ?? [];
        var argument = arguments.FirstOrDefault(a => string.Equals(a.NameColon?.Name.Identifier.ValueText, "checkId", StringComparison.Ordinal)) ??
            (arguments.Count > 1 ? arguments[1] : null);
        if (argument is null || model.GetConstantValue(argument.Expression, ct).Value is not string id || !SuppressMessageTargetsGuarded(id))
        {
            return false;
        }

        checkId = id;
        return true;
    }

    internal static ConfiguredSeverity ToConfigured(ReportDiagnostic report) => report switch
    {
        ReportDiagnostic.Error => ConfiguredSeverity.Error,
        ReportDiagnostic.Warn => ConfiguredSeverity.Warning,
        ReportDiagnostic.Info => ConfiguredSeverity.Info,
        ReportDiagnostic.Hidden => ConfiguredSeverity.Hidden,
        ReportDiagnostic.Suppress => ConfiguredSeverity.Suppressed,
        _ => ConfiguredSeverity.Default
    };

    private static string SeverityWord(ConfiguredSeverity severity) => severity switch
    {
        ConfiguredSeverity.Warning => "warning",
        ConfiguredSeverity.Info => "suggestion",
        ConfiguredSeverity.Hidden => "silent",
        ConfiguredSeverity.Suppressed => "none",
        ConfiguredSeverity.Error => "error",
        _ => "default"
    };

    internal static string Describe(string id) => id switch
    {
        "VER101" => "VER101 (unsupported contract)",
        "VER102" => "VER102 (proof failed)",
        "VER103" => "VER103 (solver could not decide)",
        "VER104" => "VER104 (Z3 missing)",
        "VER105" => "VER105 (contradictory premises)",
        "VER106" => "VER106 (vacuity check undecided)",
        "VER107" => "VER107 (this audit)",
        _ => DescriptorById.TryGetValue(id, out var d) ? $"{id} ({Lower(d.Title.ToString())})" : id
    };

    private static string Lower(string title) =>
        title.Length > 1 && char.IsUpper(title[0]) && !char.IsUpper(title[1])
            ? char.ToLowerInvariant(title[0]) + title.Substring(1)
            : title;

    private static string DescribeAll(IEnumerable<string> ids) => string.Join(", ", ids.Select(Describe));

    private static string FileName(SyntaxTree tree) =>
        string.IsNullOrEmpty(tree.FilePath) ? "<unnamed>" : System.IO.Path.GetFileName(tree.FilePath);

    private static string Where(Location location)
    {
        var span = location.GetLineSpan();
        return $"{System.IO.Path.GetFileName(span.Path)}:{span.StartLinePosition.Line + 1}";
    }

    private sealed record PragmaFinding(SyntaxTree Tree, Location Location, ImmutableArray<string> Codes, string Text)
    {
        public bool IsBare => Codes.IsEmpty;
    }

    internal sealed record AttributeFinding(string CheckId, Location Location, string Target, bool Audited);

    /// <summary>One VER107 report.</summary>
    private sealed record Finding(
        Location ReportAt,
        Location ShowAt,
        string SortKey,
        string Summary,
        string Intro,
        string Fix);

    /// <summary>What the audit looks at: the trees with Verifiable code, and the pragmas and attributes found in them.</summary>
    private readonly record struct Collected(
        ImmutableHashSet<SyntaxTree> VerifiableTrees, List<PragmaFinding> Pragmas, List<AttributeFinding> Attributes);

    private sealed class Audit
    {
        private readonly Compilation _compilation;
        private readonly AnalyzerConfigOptionsProvider _options;
        private readonly System.Threading.CancellationToken _cancellationToken;
        private readonly Action<Diagnostic> _report;
        private readonly ImmutableHashSet<SyntaxTree> _verifiableTrees;
        private readonly List<PragmaFinding> _pragmas;
        private readonly List<AttributeFinding> _attributes;
        private readonly bool _allowMissingSolver;
        private readonly DiagnosticSeverity _severity;
        private readonly SyntaxTreeOptionsProvider? _treeOptions;
        private readonly List<Finding> _findings = new();

        public Audit(
            Compilation compilation,
            AnalyzerConfigOptionsProvider options,
            Action<Diagnostic> report,
            Collected collected,
            DiagnosticSeverity severity,
            System.Threading.CancellationToken cancellationToken)
        {
            _compilation = compilation;
            _options = options;
            _cancellationToken = cancellationToken;
            _report = report;
            _severity = severity;
            _verifiableTrees = collected.VerifiableTrees;
            _pragmas = collected.Pragmas;
            _attributes = collected.Attributes;
            _treeOptions = compilation.Options.SyntaxTreeOptionsProvider;
            options.GlobalOptions.TryGetValue(
                "build_property.VerifiableAllowMissingZ3", out var allow);
            _allowMissingSolver = allow == "1" || string.Equals(allow, "true", StringComparison.OrdinalIgnoreCase);
        }

        private bool Weakens(string id, ConfiguredSeverity severity) =>
            IsWeakening(id, severity, _allowMissingSolver);

        public void Run()
        {
            AuditScope();
            AuditCompilerOptions();
            AuditGlobalConfig();
            AuditTreeConfig();
            AuditCategoryAndBulkSettings();
            AuditPragmas();
            AuditAttributes();

            foreach (var finding in _findings.OrderBy(f => f.SortKey, StringComparer.Ordinal))
            {
                var message = ElmDiagnosticFormatter.Format(
                    "PROOF CHECK WEAKENED",
                    finding.ShowAt,
                    finding.Intro,
                    spirit: Spirit,
                    fixHint: finding.Fix,
                    summary: finding.Summary);
                _report(Diagnostic.Create(ProofCheckWeakened, finding.ReportAt, _severity, additionalLocations: null, properties: null, message));
            }
        }

        /// <summary>The first finding (in report order) as a sentence, with the file when it is in source; null when there is none.</summary>
        public string? DescribeFirst()
        {
            var ordered = _findings.OrderBy(f => f.SortKey, StringComparer.Ordinal).ToList();
            if (ordered.Count == 0)
            {
                return null;
            }

            const string prefix = "Proof check weakened: ";
            var first = ordered[0];
            var text = first.Summary.StartsWith(prefix, StringComparison.Ordinal) ? first.Summary.Substring(prefix.Length) : first.Summary;
            if (first.ShowAt.IsInSource && !text.Contains(Where(first.ShowAt)))
            {
                text += " (at " + Where(first.ShowAt) + ")";
            }

            return ordered.Count == 1
                ? text
                : text + " (" + (ordered.Count - 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + " more weakened)";
        }

        private void Add(Location showAt, Location reportAt, string sortKey, string summary, string intro, string fix) =>
            _findings.Add(new Finding(reportAt, showAt, sortKey, summary, intro, fix));

        private void AddProjectWide(string sortKey, string summary, string intro, string fix) =>
            Add(Location.None, Location.None, "0|" + sortKey, summary, intro, fix);

        /// <summary>
        /// <c>&lt;VerifiableScope&gt;</c> (#110): the prover checks only the methods it names, so every other
        /// <c>[Verifiable]</c> method builds without being proved. Only the build property is reported; the scope
        /// of a <c>verifiable-query check --target</c> query is passed to the prover directly, not through it.
        /// </summary>
        private void AuditScope()
        {
            _options.GlobalOptions.TryGetValue(
                "build_property." + ScopeProperty, out var raw);
            if (Smt.VerifiableSmtAnalyzer.ParseScope(raw) is null)
            {
                return;
            }

            var value = raw!.Trim();
            AddProjectWide(
                "0|" + ScopeProperty,
                $"Proof check weakened: <{ScopeProperty}> is set to `{value}`, so [Verifiable] code outside it is not proved. Remove <{ScopeProperty}>.",
                $"The `{ScopeProperty}` build property is set to `{value}`. The prover checks only the types and methods it names; every other `[Verifiable]` method in this project builds without being proved, and nothing else reports it.",
                $"Remove `<{ScopeProperty}>` from the project file, `Directory.Build.props` or the command line (`-p:{ScopeProperty}=...`). To prove only some methods while you work, run `verifiable-query check --target <symbols>` instead; it narrows that one query, not the build.");
        }

        /// <summary><c>&lt;NoWarn&gt;</c>, <c>-nowarn</c> and rulesets end up in the compilation options.</summary>
        private void AuditCompilerOptions()
        {
            foreach (var entry in _compilation.Options.SpecificDiagnosticOptions.OrderBy(e => e.Key, StringComparer.Ordinal))
            {
                var severity = ToConfigured(entry.Value);
                if (!Weakens(entry.Key, severity))
                {
                    continue;
                }

                var id = entry.Key;
                if (severity == ConfiguredSeverity.Suppressed)
                {
                    AddProjectWide(
                        "a|" + id,
                        $"Proof check weakened: {id} is switched off for the whole project by <NoWarn>, -nowarn or a ruleset. Remove {id} from <NoWarn> (or the ruleset).",
                        $"The compiler options switch off {Describe(id)} for every file in this project, through `<NoWarn>`, `-nowarn:{id}` or a ruleset. Code with this problem now builds as if it were proved.",
                        $"Remove `{id}` from `<NoWarn>` in the project file or `Directory.Build.props`, from `-nowarn:`, or from the ruleset.");
                }
                else
                {
                    AddProjectWide(
                        "a|" + id,
                        $"Proof check weakened: {id} is lowered to {SeverityWord(severity)} for the whole project by a ruleset. Set it back to Error.",
                        $"The compiler options (usually a ruleset) lower {Describe(id)} to `{SeverityWord(severity)}` for every file in this project. Code with this problem now builds as if it were proved.",
                        $"Remove `{id}` from the ruleset (`<CodeAnalysisRuleSet>`) or set its action to `Error`.");
                }
            }
        }

        /// <summary><c>dotnet_diagnostic.ID.severity</c> in a global analyzer config (<c>.globalconfig</c>).</summary>
        private void AuditGlobalConfig()
        {
            if (_treeOptions is null)
            {
                return;
            }

            foreach (var id in GuardedIds)
            {
                if (!_treeOptions.TryGetGlobalDiagnosticValue(id, _cancellationToken, out var report))
                {
                    continue;
                }

                var severity = ToConfigured(report);
                if (!Weakens(id, severity))
                {
                    continue;
                }

                var setting = $"dotnet_diagnostic.{id}.severity = {SeverityWord(severity)}";
                AddProjectWide(
                    "b|" + id,
                    $"Proof check weakened: `{setting}` in a global analyzer config lowers {id} for the whole project. Remove it{OrSetItToError(id, " or set it to error")}.",
                    $"A global analyzer config (`.globalconfig`, or a file with `is_global = true`) sets `{setting}`. That lowers {Describe(id)} for every file, so code with this problem builds as if it were proved.",
                    $"Remove `{setting}` from the global analyzer config{OrSetItToError(id, ", or set it to `error`")}.");
            }
        }

        /// <summary><c>dotnet_diagnostic.ID.severity</c> in an <c>.editorconfig</c> section that covers verifiable files.</summary>
        private void AuditTreeConfig()
        {
            if (_treeOptions is null)
            {
                return;
            }

            var groups = new SortedDictionary<string, (string Id, ConfiguredSeverity Severity, List<string> Files)>(StringComparer.Ordinal);
            foreach (var tree in _verifiableTrees)
            {
                foreach (var id in GuardedIds)
                {
                    if (!_treeOptions.TryGetDiagnosticValue(tree, id, _cancellationToken, out var report))
                    {
                        continue;
                    }

                    var severity = ToConfigured(report);
                    if (!Weakens(id, severity))
                    {
                        continue;
                    }

                    var key = id + "|" + (int)severity;
                    if (!groups.TryGetValue(key, out var group))
                    {
                        group = (id, severity, new List<string>());
                        groups[key] = group;
                    }

                    group.Files.Add(FileName(tree));
                }
            }

            foreach (var group in groups.Values)
            {
                var setting = $"dotnet_diagnostic.{group.Id}.severity = {SeverityWord(group.Severity)}";
                var files = FormatFiles(group.Files);
                AddProjectWide(
                    "c|" + group.Id,
                    $"Proof check weakened: `{setting}` in .editorconfig lowers {group.Id} in {files}. Remove it{OrSetItToError(group.Id, " or set it to error")}.",
                    $"An `.editorconfig` section sets `{setting}` for {files}. That lowers {Describe(group.Id)} there, so code with this problem builds as if it were proved.",
                    $"Remove `{setting}` from the `.editorconfig` section that matches these files{OrSetItToError(group.Id, ", or set it to `error`")}.");
            }
        }

        /// <summary>
        /// <c>dotnet_analyzer_diagnostic.category-Verifiable.SMT.severity</c> and <c>dotnet_analyzer_diagnostic.severity</c>.
        /// An ID-specific setting takes precedence, so IDs that have one are left to the checks above. Each file is judged
        /// on its own settings (#146: before, a group of files was judged by its first file only), and files that lower
        /// the same IDs the same way are reported together.
        /// </summary>
        private void AuditCategoryAndBulkSettings()
        {
            var provider = _options;
            var global = provider.GlobalOptions;
            var settingKeys = GuardedIds
                .Select(id => CategoryKey(CategoryOf(id)))
                .Distinct(StringComparer.Ordinal)
                .Concat([BulkKey])
                .ToArray();

            foreach (var key in settingKeys)
            {
                global.TryGetValue(key, out var globalValue);
                if (globalValue is not null)
                {
                    ReportCategorySetting(key, globalValue, Affected(key, globalValue, tree: null), files: null);
                }

                var perFile = new SortedDictionary<string, (string Value, List<string> Ids, List<SyntaxTree> Trees)>(StringComparer.Ordinal);
                foreach (var tree in _verifiableTrees)
                {
                    if (!provider.GetOptions(tree).TryGetValue(key, out var treeValue) ||
                        string.Equals(treeValue, globalValue, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var ids = Affected(key, treeValue, tree);
                    var groupKey = treeValue + "|" + string.Join(",", ids);
                    if (!perFile.TryGetValue(groupKey, out var group))
                    {
                        group = (treeValue, ids, new List<SyntaxTree>());
                        perFile[groupKey] = group;
                    }

                    group.Trees.Add(tree);
                }

                foreach (var group in perFile.Values)
                {
                    ReportCategorySetting(key, group.Value, group.Ids, group.Trees);
                }
            }
        }

        /// <summary>The guarded IDs that <paramref name="key"/> set to <paramref name="rawValue"/> lowers in <paramref name="tree"/> (or project-wide).</summary>
        private List<string> Affected(string key, string rawValue, SyntaxTree? tree)
        {
            var severity = SuppressionKernel.ParseSeverity(rawValue.Trim().ToLowerInvariant());
            return GuardedIds
                .Where(id => CoveredBy(key, id) && !HasIdSpecificSetting(id, tree) && !HasCategorySettingBelowBulk(key, id, tree))
                .Where(id => Weakens(id, severity))
                .ToList();
        }

        /// <summary>The advice to set <paramref name="id"/> to an error, but for <c>VER010</c>, whose information form that would raise.</summary>
        private static string OrSetItToError(string id, string advice) => string.Equals(id, RuleNotChecked, StringComparison.Ordinal) ? "" : advice;

        private void ReportCategorySetting(string key, string rawValue, List<string> affected, List<SyntaxTree>? files)
        {
            if (affected.Count == 0)
            {
                return;
            }

            var severity = SuppressionKernel.ParseSeverity(rawValue.Trim().ToLowerInvariant());
            var setting = $"{DisplayKey(key)} = {SeverityWord(severity)}";
            var scope = files is null ? "the whole project" : FormatFiles(files.Select(FileName).ToList());
            var source = files is null ? "a global analyzer config" : "an `.editorconfig` section";
            // Setting VER010 to error would raise its information form too, which refuses nothing: only removing helps.
            var explicitFix = string.Join(", ", affected.Where(id => !string.Equals(id, RuleNotChecked, StringComparison.Ordinal)).Select(id => $"`dotnet_diagnostic.{id}.severity = error`"));
            AddProjectWide(
                "d|" + key + "|" + scope,
                $"Proof check weakened: `{setting}` lowers {string.Join(", ", affected)} in {scope}. Remove it{(affected.Contains(RuleNotChecked) ? "" : ", or add dotnet_diagnostic.<ID>.severity = error for each of these IDs")}.",
                $"{Capitalize(source)} sets `{setting}`. That lowers {DescribeAll(affected)} in {scope}, so code with these problems builds as if it were proved.",
                affected.Contains(RuleNotChecked)
                    ? $"Remove `{setting}`: {RuleNotChecked} can only be left unset."
                    : $"Remove `{setting}`, or keep it and add {explicitFix}; a setting for one ID wins over a category or all-analyzers setting.");
        }

        private static bool CoveredBy(string key, string id) =>
            key == BulkKey || key == CategoryKey(CategoryOf(id));

        /// <summary>
        /// A category setting beats the all-analyzers setting, so the latter does not apply where one exists. Roslyn
        /// ignores a category value it cannot read, and then the all-analyzers setting applies after all (#146). For the
        /// whole project (<paramref name="tree"/> null), every file with <c>[Verifiable]</c> code must have one.
        /// </summary>
        private bool HasCategorySettingBelowBulk(string key, string id, SyntaxTree? tree)
        {
            if (key != BulkKey)
            {
                return false;
            }

            var categoryKey = CategoryKey(CategoryOf(id));
            var provider = _options;
            bool Shields(AnalyzerConfigOptions options) =>
                options.TryGetValue(categoryKey, out var value) && IsReadableSeverity(value);
            return tree is null
                ? Shields(provider.GlobalOptions) && _verifiableTrees.All(t => Shields(provider.GetOptions(t)))
                : Shields(provider.GetOptions(tree));
        }

        /// <summary>Whether Roslyn reads <paramref name="value"/> as a severity (it compares without case).</summary>
        private static bool IsReadableSeverity(string value) =>
            value.Trim().ToLowerInvariant() is "default" or "error" or "warning" or "suggestion" or "silent" or "refactoring" or "none";

        private bool HasIdSpecificSetting(string id, SyntaxTree? tree)
        {
            if (_compilation.Options.SpecificDiagnosticOptions.ContainsKey(id))
            {
                return true;
            }

            if (_treeOptions is null)
            {
                return false;
            }

            if (_treeOptions.TryGetGlobalDiagnosticValue(id, _cancellationToken, out _))
            {
                return true;
            }

            var trees = tree is null ? (IEnumerable<SyntaxTree>)_verifiableTrees : [tree];
            return trees.All(t => _treeOptions.TryGetDiagnosticValue(t, id, _cancellationToken, out _)) && trees.Any();
        }

        private static string CategoryKey(string category) =>
            "dotnet_analyzer_diagnostic.category-" + category.ToLowerInvariant() + ".severity";

        private static string DisplayKey(string key) =>
            AllDescriptors.Select(d => d.Category).FirstOrDefault(c => CategoryKey(c) == key) is { } category
                ? "dotnet_analyzer_diagnostic.category-" + category + ".severity"
                : key;

        /// <summary>Whether VER107 itself could be hidden at a location in this file, so a located report might not be seen.</summary>
        private bool AuditCanBeHiddenIn(SyntaxTree tree)
        {
            if (_pragmas.Any(p => p.Tree == tree && (p.IsBare || p.Codes.Contains(SuppressionKernel.AuditId))))
            {
                return true;
            }

            if (_attributes.Any(a => string.Equals(IdOf(a.CheckId), SuppressionKernel.AuditId, StringComparison.Ordinal)))
            {
                return true;
            }

            return _treeOptions is not null &&
                   _treeOptions.TryGetDiagnosticValue(tree, SuppressionKernel.AuditId, _cancellationToken, out var report) &&
                   Weakens(SuppressionKernel.AuditId, ToConfigured(report));
        }

        private void AuditPragmas()
        {
            foreach (var pragma in _pragmas)
            {
                if (!_verifiableTrees.Contains(pragma.Tree))
                {
                    continue;
                }

                var ids = pragma.IsBare
                    ? GuardedIds.ToList()
                    : pragma.Codes.Where(c => Weakens(c, ConfiguredSeverity.Suppressed)).Distinct().ToList();
                if (ids.Count == 0)
                {
                    continue;
                }

                var reportAt = AuditCanBeHiddenIn(pragma.Tree) ? Location.None : pragma.Location;
                var where = reportAt == Location.None ? " at " + Where(pragma.Location) : string.Empty;
                var sortKey = "1|" + pragma.Tree.FilePath + "|" + pragma.Location.SourceSpan.Start.ToString("D9");
                if (pragma.IsBare)
                {
                    Add(pragma.Location, reportAt, sortKey,
                        $"Proof check weakened: `#pragma warning disable` with no IDs{where} also hides proof errors. List only the warnings you mean.",
                        $"`#pragma warning disable` with no IDs switches off every warning and every analyzer error from here to the end of the file or the next `#pragma warning restore`. That includes {DescribeAll(GuardedIds.Where(SuppressionKernel.IsProofCheckId))} and every other Verifiable error, so code here can build without being proved.",
                        "Name the warnings you mean, for example `#pragma warning disable CS0168`, so proof checks stay on.");
                }
                else
                {
                    var list = string.Join(", ", ids);
                    Add(pragma.Location, reportAt, sortKey,
                        $"Proof check weakened: `{pragma.Text}`{where} hides {list}. Remove {list} from the pragma and fix what it reports.",
                        $"`{pragma.Text}` switches off {DescribeAll(ids)} from here to the end of the file or the next `#pragma warning restore`. Code here with this problem builds as if it were proved.",
                        $"Remove {list} from the pragma, then fix what it reports. To leave a member out of verification on purpose, mark it `[Unverifiable]` instead.");
                }
            }
        }

        private void AuditAttributes()
        {
            foreach (var attribute in _attributes)
            {
                var id = IdOf(attribute.CheckId);
                var tree = attribute.Location.SourceTree;
                var reportAt = tree is null || AuditCanBeHiddenIn(tree) ? Location.None : attribute.Location;
                var where = reportAt == Location.None ? " at " + Where(attribute.Location) : string.Empty;
                var isAssembly = attribute.Target == "assembly";
                var what = isAssembly ? "[assembly: SuppressMessage]" : "[SuppressMessage]";
                var scope = isAssembly ? "the members it targets (or, with no target, the whole project)" : $"`{attribute.Target}`";
                Add(attribute.Location, reportAt,
                    "2|" + tree?.FilePath + "|" + attribute.Location.SourceSpan.Start.ToString("D9"),
                    $"Proof check weakened: {what} for \"{attribute.CheckId}\"{where} hides {id}. Remove the attribute and fix what it reports.",
                    $"A `{what}` attribute with check ID `\"{attribute.CheckId}\"` switches off {Describe(id)} in {scope}. Code there with this problem builds as if it were proved.",
                    isAssembly
                        ? "Remove the attribute (it is often in `GlobalSuppressions.cs`), then fix what it reports. To leave a member out of verification on purpose, mark it `[Unverifiable]` instead."
                        : "Remove the attribute, then fix what it reports. To leave a member out of verification on purpose, mark it `[Unverifiable]` instead.");
            }
        }

        private static string FormatFiles(List<string> files)
        {
            var sorted = files.Distinct().OrderBy(f => f, StringComparer.Ordinal).ToList();
            return sorted.Count <= 3
                ? string.Join(", ", sorted)
                : string.Join(", ", sorted.Take(3)) + $" and {sorted.Count - 3} more file(s)";
        }

        private static string Capitalize(string text) =>
            text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);
    }
}
