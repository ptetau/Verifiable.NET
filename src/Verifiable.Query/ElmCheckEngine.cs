using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Analyzers;
using Verifiable.Analyzers.Smt;

namespace Verifiable.Query;

/// <summary>
/// Full in-process Elm diagnostic checker (<c>verifiable-query check</c>) and <c>dotnet build</c>
/// SARIF wrapper (<c>verifiable-query build</c>), running Roslyn C# checks, all Verifiable analyzers,
/// and <see cref="VerifiableNullabilitySuppressor"/> without MSBuild's single-line truncation.
/// </summary>
internal static class ElmCheckEngine
{
    public static CheckReport CheckCompilation(
        CSharpCompilation compilation,
        IReadOnlyList<Diagnostic> compilationErrors,
        string? z3Path,
        bool includeWarnings = true,
        IReadOnlyList<string>? scope = null,
        int? timeoutMs = null,
        IReadOnlyList<Diagnostic>? generatorDiagnostics = null,
        IReadOnlyList<string>? additionalFiles = null,
        int? rlimit = null,
        bool profile = false,
        IReadOnlyDictionary<string, string>? buildProperties = null,
        List<Diagnostic>? suppressedSink = null)
    {
        var fromGenerators = (generatorDiagnostics ?? Array.Empty<Diagnostic>())
            .Where(d => includeWarnings || d.Severity == DiagnosticSeverity.Error)
            .Select(d =>
            {
                var span = d.Location.GetLineSpan();
                var severity = d.Severity == DiagnosticSeverity.Error ? "error" : "warning";
                var message = d.GetMessage();
                var block = ElmDiagnosticFormatter.Format($"{severity.ToUpperInvariant()} {d.Id}", d.Location, message);
                var normalized = block.Replace("\r\n", "\n");
                var bannerIdx = normalized.IndexOf("\n-- ", StringComparison.Ordinal);
                return new PresentedDiagnostic(d.Id, severity, span.Path ?? string.Empty, span.StartLinePosition.Line + 1, span.StartLinePosition.Character + 1,
                    FirstLine(message), bannerIdx >= 0 ? normalized.Substring(bannerIdx + 1) : normalized,
                    DiagnosticFacts.From(d.Properties, normalized, null));
            })
            .ToList();
        var report = CheckCompilationCore(compilation, compilationErrors, z3Path, includeWarnings, scope, timeoutMs, additionalFiles, rlimit, profile, buildProperties, suppressedSink);
        if (fromGenerators.Count == 0) return report;
        return report with
        {
            ErrorCount = report.ErrorCount + fromGenerators.Count(d => d.Severity == "error"),
            WarningCount = report.WarningCount + fromGenerators.Count(d => d.Severity == "warning"),
            Diagnostics = fromGenerators.Concat(report.Diagnostics).ToList(),
        };
    }

    private static CheckReport CheckCompilationCore(
        CSharpCompilation compilation,
        IReadOnlyList<Diagnostic> compilationErrors,
        string? z3Path,
        bool includeWarnings,
        IReadOnlyList<string>? scope,
        int? timeoutMs,
        IReadOnlyList<string>? additionalFiles = null,
        int? rlimit = null,
        bool profile = false,
        IReadOnlyDictionary<string, string>? buildProperties = null,
        List<Diagnostic>? suppressedSink = null)
    {
        if (compilationErrors.Count > 0)
        {
            var rewritten = ElmCSharpDiagnosticRewriter.RewriteAll(compilation, compilationErrors, maxErrors: 8);
            var list = new List<PresentedDiagnostic>(rewritten.Count);
            foreach (var rw in rewritten)
            {
                var (file, line, col) = GetCoords(rw.Location);
                list.Add(new PresentedDiagnostic(
                    rw.DiagnosticId,
                    "error",
                    file,
                    line,
                    col,
                    FirstLine(rw.Message),
                    ElmSarifPresenter.FormatRewrittenElmBlock(rw)));
            }
            return new CheckReport("check", compilationErrors.Count, 0, 0, list, Profile: profile ? Array.Empty<SolverProfileEntry>() : null);
        }

        var analyzers = ImmutableArray.Create<DiagnosticAnalyzer>(
            new VerifiableGatekeeperAnalyzer(),
            new LinearObligationAnalyzer(),
            new SpecQualityAnalyzer(),
            // VER008 in checked code and on a write of an alias's Value always (#366); elsewhere only where the caller passes
            // the project's VerifiableEnforceInboundBoundary (`check` and `attest` do).
            new InboundBoundaryAnalyzer(),
            // VER010 is an error, so `check` may not say "proved" of a project whose build it fails (#366).
            new RuledFormAnalyzer(),
            // The scope goes to the prover directly, not as the VerifiableScope build property, which
            // ProofSuppressionAuditor reports as a weakened build (VER107): a scoped query is not one (#110).
            new VerifiableSmtAnalyzer(scope),
            new ProofSuppressionAuditor(),
            new ClauseCoverageAnalyzer(),
            new HoleAnalyzer(),
            new ContractLockAnalyzer(),
            new MigrationAnalyzer(),
            new EffectsUnionAnalyzer(),
            new VerifiableNullabilitySuppressor());

        var configProvider = new DictAnalyzerConfigOptionsProvider(z3Path, timeoutMs, rlimit, buildProperties);
        // The files `dotnet build` passes as AdditionalFiles: the clause manifest and the contract lock.
        var additional = (additionalFiles ?? Array.Empty<string>())
            .Where(File.Exists)
            .Select(f => (AdditionalText)new FileAdditionalText(f))
            .ToImmutableArray();
        var analyzerOptions = new AnalyzerOptions(additional, configProvider);
        var withAnalyzersOptions = new CompilationWithAnalyzersOptions(
            analyzerOptions,
            onAnalyzerException: null,
            concurrentAnalysis: true,
            logAnalyzerExecutionTime: false,
            reportSuppressedDiagnostics: true);

        System.Collections.Concurrent.ConcurrentQueue<SolverProfileEntry>? profileQueue = profile ? new() : null;
        var prevProfile = Z3SolverRunner.ActiveProfile.Value;
        Z3SolverRunner.ActiveProfile.Value = profileQueue;
        ImmutableArray<Diagnostic> allDiags;
        try
        {
            var cwa = compilation.WithAnalyzers(analyzers, withAnalyzersOptions);
            allDiags = cwa.GetAllDiagnosticsAsync().GetAwaiter().GetResult();
        }
        finally
        {
            Z3SolverRunner.ActiveProfile.Value = prevProfile;
        }

        var presented = new List<PresentedDiagnostic>();
        var errorCount = 0;
        var warningCount = 0;
        var suppressedCount = 0;

        foreach (var d in allDiags
            .OrderBy(d => d.Severity == DiagnosticSeverity.Error ? 0 : 1)
            .ThenBy(d => d.Location.SourceTree?.FilePath ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(d => d.Location.SourceSpan.Start))
        {
            if (d.IsSuppressed)
            {
                if (d.Id is "CS8602" or "CS8604")
                {
                    suppressedCount++;
                }
                suppressedSink?.Add(d);
                continue;
            }

            if (d.Severity == DiagnosticSeverity.Hidden || d.Severity == DiagnosticSeverity.Info)
            {
                continue;
            }

            if (d.Severity == DiagnosticSeverity.Warning && !includeWarnings)
            {
                continue;
            }

            // A scoped check reports only what concerns the symbols asked for. Compilation-wide
            // diagnostics with no source location (such as a missing Z3) always stay.
            if (scope is not null && d.Location.IsInSource &&
                !SymbolInScope(DiagnosticFacts.From(d.Properties, string.Empty, DiagnosticFacts.EnclosingSymbol(compilation, d.Location)).Symbol, scope))
            {
                continue;
            }

            var severity = d.Severity == DiagnosticSeverity.Error ? "error" : "warning";
            if (d.Severity == DiagnosticSeverity.Error) errorCount++;
            else warningCount++;

            var (file, line, col) = GetCoords(d.Location);
            var rawMsg = d.GetMessage();

            if (d.Id.StartsWith("VER", StringComparison.OrdinalIgnoreCase) && rawMsg.Contains("\n-- "))
            {
                var normalized = rawMsg.Replace("\r\n", "\n");
                var bannerIdx = normalized.IndexOf("\n-- ", StringComparison.Ordinal);
                var summary = normalized.Substring(0, bannerIdx).Trim();
                var elmBody = normalized.Substring(bannerIdx + 1);
                presented.Add(new PresentedDiagnostic(d.Id, severity, file, line, col, summary, elmBody,
                    DiagnosticFacts.From(d.Properties, elmBody, DiagnosticFacts.EnclosingSymbol(compilation, d.Location), ClauseIds.ForLocation(d.Location))));
            }
            else if (d.Id.StartsWith("CS", StringComparison.OrdinalIgnoreCase))
            {
                var rw = ElmCSharpDiagnosticRewriter.Rewrite(compilation, [d]);
                presented.Add(new PresentedDiagnostic(d.Id, severity, file, line, col, FirstLine(rw.Message), ElmSarifPresenter.FormatRewrittenElmBlock(rw)));
            }
            else
            {
                var block = ElmDiagnosticFormatter.Format(
                    $"{severity.ToUpperInvariant()} {d.Id}",
                    d.Location,
                    rawMsg);
                var normalized = block.Replace("\r\n", "\n");
                var bannerIdx = normalized.IndexOf("\n-- ", StringComparison.Ordinal);
                var elmBody = bannerIdx >= 0 ? normalized.Substring(bannerIdx + 1) : normalized;
                presented.Add(new PresentedDiagnostic(d.Id, severity, file, line, col, FirstLine(rawMsg), elmBody,
                    DiagnosticFacts.From(d.Properties, elmBody, DiagnosticFacts.EnclosingSymbol(compilation, d.Location), ClauseIds.ForLocation(d.Location))));
            }
        }

        IReadOnlyList<SolverProfileEntry>? profileEntries = null;
        if (profileQueue is not null)
        {
            profileEntries = profileQueue
                .OrderByDescending(p => p.RlimitCount)
                .ThenBy(p => p.Symbol, StringComparer.Ordinal)
                .ThenBy(p => p.Line)
                .ThenBy(p => p.Obligation, StringComparer.Ordinal)
                .ThenBy(p => p.Contract, StringComparer.Ordinal)
                .ToList();
        }

        return new CheckReport("check", errorCount, warningCount, suppressedCount, presented, Profile: profileEntries);
    }

    public static (int ExitCode, CheckReport Report, string? BuildError) RunDotnetBuild(
        string targetPath,
        IReadOnlyList<string> extraArgs,
        bool includeWarnings = true)
    {
        var tempSarif = Path.Combine(Path.GetTempPath(), $"verifiable-elm-{Guid.NewGuid():N}.sarif");
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "dotnet",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("build");
            psi.ArgumentList.Add(targetPath);
            psi.ArgumentList.Add($"-p:ErrorLog={tempSarif},version=2.1");
            psi.ArgumentList.Add("--nologo");
            foreach (var arg in extraArgs)
            {
                psi.ArgumentList.Add(arg);
            }

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return (3, new CheckReport("build", 1, 0, 0, Array.Empty<PresentedDiagnostic>()), "Failed to launch `dotnet build`.");
            }

            var stdout = proc.StandardOutput.ReadToEnd();
            var stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit();

            if (File.Exists(tempSarif))
            {
                var sarifText = File.ReadAllText(tempSarif);
                CSharpCompilation? comp = null;
                if (targetPath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) && File.Exists(targetPath))
                {
                    var loaded = WorkspaceLoader.Load(targetPath, Array.Empty<string>(), null);
                    comp = loaded.Compilation;
                }

                var report = ElmSarifPresenter.PresentSarif(sarifText, comp, includeWarnings);
                var exit = proc.ExitCode == 0 ? 0 : 1;
                return (exit, report with { Mode = "build" }, null);
            }

            if (proc.ExitCode == 0)
            {
                return (0, new CheckReport("build", 0, 0, 0, Array.Empty<PresentedDiagnostic>()), null);
            }

            var combined = string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stderr}\n{stdout}";
            return (1, new CheckReport("build", 1, 0, 0, Array.Empty<PresentedDiagnostic>()), combined.Trim());
        }
        finally
        {
            try
            {
                if (File.Exists(tempSarif)) File.Delete(tempSarif);
            }
            catch
            {
                // Ignore temp cleanup failure
            }
        }
    }

    /// <summary>
    /// The outcome of a check or build, in the same five words every command uses: code that does not
    /// compile is an input error, a missing Z3 is a missing tool, any other error is a refutation unless
    /// every error is an undecided proof (VER103, VER106).
    /// </summary>
    public static AgentOutcome Classify(CheckReport report)
    {
        var errors = report.Diagnostics.Where(d => d.Severity == "error").ToList();
        if (errors.Count == 0) return report.ErrorCount > 0 ? AgentOutcome.Refuted : AgentOutcome.Proved;
        if (errors.Any(d => d.RuleId.StartsWith("CS", StringComparison.Ordinal) || d.RuleId is "VER404")) return AgentOutcome.InputError;
        if (errors.Any(d => d.RuleId == "VER104")) return AgentOutcome.ToolMissing;
        if (errors.All(d => d.RuleId is "VER103" or "VER106")) return AgentOutcome.Undecided;
        return AgentOutcome.Refuted;
    }

    public static string FormatCheckReport(
        CheckReport report,
        string format,
        bool agentMode,
        int limit = AgentOutput.DefaultLimit,
        int offset = 0)
    {
        if (format.Equals("json", StringComparison.OrdinalIgnoreCase))
        {
            return BuildJson(report, indented: true, limit, offset);
        }

        var sb = new StringBuilder();
        if (report.Diagnostics.Count == 0)
        {
            sb.AppendLine(ElmDiagnosticFormatter.BuildHeader("CHECK PASSED", string.Empty));
            sb.AppendLine();
            sb.Append("All C# compilation, Gatekeeper, Linear Obligation, and Z3 SMT proof checks passed with 0 errors.");
            if (report.SuppressedWarningCount > 0)
            {
                sb.AppendLine();
                sb.AppendLine();
                sb.Append($"Note: {report.SuppressedWarningCount} C# nullable {(report.SuppressedWarningCount == 1 ? "warning was" : "warnings were")} automatically suppressed after Z3 proved non-null.");
            }
        }
        else
        {
            for (var i = 0; i < report.Diagnostics.Count; i++)
            {
                if (i > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine();
                }
                sb.Append(report.Diagnostics[i].ElmBlock.TrimEnd());
            }

            sb.AppendLine();
            sb.AppendLine();
            var summaryParts = new List<string>();
            if (report.ErrorCount > 0) summaryParts.Add($"{report.ErrorCount} {(report.ErrorCount == 1 ? "error" : "errors")}");
            if (report.WarningCount > 0) summaryParts.Add($"{report.WarningCount} {(report.WarningCount == 1 ? "warning" : "warnings")}");
            if (report.SuppressedWarningCount > 0) summaryParts.Add($"{report.SuppressedWarningCount} Z3-proved nullable suppressed");
            sb.Append($"Summary: {string.Join(", ", summaryParts)}.");
        }

        if (report.Stats is { } stats)
        {
            sb.AppendLine();
            sb.AppendLine();
            sb.Append($"Stats: {stats.ElapsedMs} ms, {stats.Queries} proof queries ({stats.MemoryCacheHits} from memory cache, {stats.DiskCacheHits} from disk cache, {stats.SolverRuns} solved by Z3).");
        }

        if (report.Profile is { } prof)
        {
            sb.AppendLine();
            sb.AppendLine();
            sb.AppendLine($"Profile ({prof.Count} {(prof.Count == 1 ? "obligation" : "obligations")}):");
            foreach (var p in prof.Take(20))
            {
                var reasonSuffix = p.ReasonUnknown is null ? string.Empty : $" (reason: {p.ReasonUnknown})";
                sb.AppendLine($"  {p.RlimitCount,10} steps  [{p.Source,-6} {p.Status,-7}]  {p.Symbol} ({p.Obligation})  {AgentOutput.NormalizePath(p.FilePath)}:{p.Line}{reasonSuffix}");
            }
            if (prof.Count > 20)
            {
                sb.Append($"  ... and {prof.Count - 20} more (use --format json for full profile).");
            }
        }

        if (agentMode)
        {
            sb.AppendLine();
            sb.Append("<verifiable-check-result>")
                .Append(BuildJson(report, indented: false, limit, offset))
                .Append("</verifiable-check-result>");
        }

        return sb.ToString().TrimEnd();
    }

    internal static string BuildJson(CheckReport report, bool indented, int limit, int offset)
    {
        var outcome = Classify(report);
        var page = AgentOutput.Slice(report.Diagnostics.Count, offset, limit);
        return AgentOutput.Write(indented, w =>
        {
            w.WriteStartObject();
            w.WriteString("schema", AgentOutput.SchemaId("check"));
            w.WriteString("command", report.Mode);
            w.WriteString("status", AgentOutput.StatusWord(outcome));
            w.WriteNumber("exitCode", (int)outcome);
            w.WriteNumber("errors", report.ErrorCount);
            w.WriteNumber("warnings", report.WarningCount);
            w.WriteNumber("suppressedNullableWarnings", report.SuppressedWarningCount);
            w.WriteStartArray("diagnostics");
            for (var idx = page.Offset; idx < page.Offset + page.Count; idx++)
            {
                WriteDiagnostic(w, report.Diagnostics[idx]);
            }
            w.WriteEndArray();
            AgentOutput.WritePage(w, page, limit);
            if (report.Stats is { } st)
            {
                w.WriteStartObject("stats");
                w.WriteNumber("elapsedMs", st.ElapsedMs);
                w.WriteNumber("queries", st.Queries);
                w.WriteNumber("memoryCacheHits", st.MemoryCacheHits);
                w.WriteNumber("diskCacheHits", st.DiskCacheHits);
                w.WriteNumber("solverRuns", st.SolverRuns);
                w.WriteEndObject();
            }
            else
            {
                w.WriteNull("stats");
            }
            if (report.Profile is { } prof)
            {
                w.WriteStartArray("profile");
                foreach (var p in prof)
                {
                    w.WriteStartObject();
                    w.WriteString("symbol", p.Symbol);
                    w.WriteString("obligation", p.Obligation);
                    w.WriteString("contract", p.Contract);
                    w.WriteString("file", AgentOutput.NormalizePath(p.FilePath));
                    w.WriteNumber("line", p.Line);
                    w.WriteString("status", p.Status);
                    w.WriteString("source", p.Source);
                    w.WriteNumber("rlimitCount", p.RlimitCount);
                    AgentOutput.StringOrNull(w, "reasonUnknown", p.ReasonUnknown);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            }
            w.WriteEndObject();
        });
    }

    /// <summary>
    /// One diagnostic in the shape every command shares: rule, severity, clause, symbol, file and
    /// line, contract, reason, counterexample, fix, and a one-line summary.
    /// </summary>
    internal static void WriteDiagnostic(System.Text.Json.Utf8JsonWriter w, PresentedDiagnostic d)
    {
        var facts = d.Facts ?? DiagnosticFacts.From(null, d.ElmBlock, null);
        w.WriteStartObject();
        w.WriteString("rule", d.RuleId);
        w.WriteString("severity", d.Severity);
        AgentOutput.StringOrNull(w, "clause", facts.Clause);
        AgentOutput.StringOrNull(w, "symbol", facts.Symbol);
        w.WriteString("file", AgentOutput.NormalizePath(d.FilePath));
        w.WriteNumber("line", d.Line);
        w.WriteNumber("column", d.Column);
        AgentOutput.StringOrNull(w, "obligation", facts.Obligation);
        AgentOutput.StringOrNull(w, "contract", facts.Contract);
        AgentOutput.StringOrNull(w, "reason", facts.Reason);
        AgentOutput.RawOrNull(w, "counterexample", facts.CounterexampleJson);
        AgentOutput.StringOrNull(w, "fix", facts.Fix);
        w.WriteString("summary", d.Summary);
        w.WriteEndObject();
    }

    private static (string File, int Line, int Col) GetCoords(Location loc)
    {
        if (loc == Location.None || !loc.IsInSource) return (string.Empty, 0, 0);
        var span = loc.GetMappedLineSpan();
        var path = span.Path ?? loc.SourceTree?.FilePath ?? string.Empty;
        return (path, span.StartLinePosition.Line + 1, span.StartLinePosition.Character + 1);
    }

    private static string FirstLine(string text)
    {
        var idx = text.IndexOfAny(['\r', '\n']);
        return idx >= 0 ? text.Substring(0, idx).Trim() : text.Trim();
    }

    /// <summary>
    /// True when a diagnostic's <c>Type.Member</c> symbol is named in the scope, either exactly or by its type.
    /// </summary>
    internal static bool SymbolInScope(string? symbol, IReadOnlyList<string> scope)
    {
        if (symbol is null) return false;
        var dot = symbol.IndexOf('.');
        var type = dot < 0 ? symbol : symbol.Substring(0, dot);
        foreach (var entry in scope)
        {
            // Diagnostics name symbols as `Type.Member`; scope entries may also carry a namespace,
            // so compare the entry's last segment as a type and its last two as a member.
            var parts = entry.Split('.');
            var lastTwo = parts.Length >= 2 ? parts[^2] + "." + parts[^1] : null;
            if (entry == symbol || entry == type || lastTwo == symbol || parts[^1] == type) return true;
        }
        return false;
    }

    /// <summary>
    /// Every <c>Type</c> and <c>Type.Member</c> name in source, simple and namespace-qualified, for checking that a
    /// scope names something real.
    /// </summary>
    internal static HashSet<string> KnownSymbolNames(CSharpCompilation compilation)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tree in compilation.SyntaxTrees)
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var decl in tree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.BaseTypeDeclarationSyntax>())
            {
                if (model.GetDeclaredSymbol(decl) is not INamedTypeSymbol type) continue;
                var full = type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
                names.Add(type.Name);
                names.Add(full);
                foreach (var m in type.GetMembers())
                {
                    if (m.IsImplicitlyDeclared) continue;
                    var member = m is IMethodSymbol { MethodKind: MethodKind.Constructor } ? type.Name : m.Name;
                    names.Add(type.Name + "." + member);
                    names.Add(full + "." + member);
                }
            }
        }
        return names;
    }

    private sealed class DictAnalyzerConfigOptionsProvider(
        string? z3Path, int? timeoutMs = null, int? rlimit = null, IReadOnlyDictionary<string, string>? buildProperties = null) : AnalyzerConfigOptionsProvider
    {
        private readonly AnalyzerConfigOptions _global = new DictOptions(z3Path, timeoutMs, rlimit, buildProperties);
        public override AnalyzerConfigOptions GlobalOptions => _global;
        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => _global;
        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => _global;

        private sealed class DictOptions(string? z3Path, int? timeoutMs, int? rlimit, IReadOnlyDictionary<string, string>? buildProperties) : AnalyzerConfigOptions
        {
            public override bool TryGetValue(string key, out string value)
            {
                // Project build properties (attest passes the project's own Verifiable* settings), then the options of this run.
                if (buildProperties is not null &&
                    key.StartsWith("build_property.", StringComparison.Ordinal) &&
                    buildProperties.TryGetValue(key.Substring("build_property.".Length), out var projectValue))
                {
                    value = projectValue;
                    return true;
                }
                if (key == "build_property.VerifiableZ3Path" && !string.IsNullOrWhiteSpace(z3Path))
                {
                    value = z3Path!;
                    return true;
                }
                if (key == "build_property.VerifiableZ3TimeoutMs" && timeoutMs is int t)
                {
                    value = t.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    return true;
                }
                if (key == "build_property.VerifiableZ3Rlimit" && rlimit is int rl)
                {
                    value = rl.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    return true;
                }
                value = string.Empty;
                return false;
            }
        }
    }
}

/// <summary>An AdditionalFiles item read from disk.</summary>
internal sealed class FileAdditionalText(string path) : AdditionalText
{
    public override string Path { get; } = System.IO.Path.GetFullPath(path);

    public override Microsoft.CodeAnalysis.Text.SourceText GetText(CancellationToken cancellationToken = default) =>
        Microsoft.CodeAnalysis.Text.SourceText.From(File.ReadAllText(Path), System.Text.Encoding.UTF8);
}
