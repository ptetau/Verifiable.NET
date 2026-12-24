using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Analyzers;
using Verifiable.Core;

namespace Verifiable.Query;

/// <summary>
/// <c>verifiable-query attest &lt;project-or-sln&gt; [--out file]</c> (#205): verifies a project with every Verifiable
/// check forced on, whatever the project's own build says (<c>&lt;RunAnalyzers&gt;false</c>, <c>&lt;NoWarn&gt;</c>, an
/// <c>.editorconfig</c>, a third-party <c>DiagnosticSuppressor</c>), and writes a deterministic attestation of what was
/// verified with what (schema <c>verifiable-query/attest@1</c>). It fails unless the project is cleanly verified: any
/// setting or attribute that weakens a check, a <c>Spec.Hole</c>, a changed locked contract, an uncovered clause, a
/// refuted or undecided proof, or code that does not compile.
/// </summary>
/// <remarks>
/// The sources are compiled in-process the way <c>check</c> compiles them (<see cref="WorkspaceLoader"/>), with only the
/// Verifiable analyzers and generators, so nothing in the build can switch them off. The build's own settings are read
/// separately from the project file, every <c>Directory.Build.props</c> / <c>.targets</c> above it, its ruleset and its
/// <c>.editorconfig</c> / <c>.globalconfig</c> files, and are judged by the same rules as <c>VER107</c>. The project
/// files are scanned, not evaluated: a setting under any condition counts, and properties passed on the command line
/// (<c>-p:</c>) are not seen.
/// </remarks>
internal static class AttestCommand
{
    internal sealed record Result(int ExitCode, string Json, IReadOnlyList<string> Problems);

    /// <summary>One reason the attestation fails, or a note about it.</summary>
    private sealed record Finding(string Kind, string Id, string Project, string? File, int Line, string Message);

    private sealed record Located(string Symbol, string File, int Line);

    private sealed record ProjectAttestation(
        string Project,
        IReadOnlyList<(string Path, string Sha256)> Sources,
        IReadOnlyList<(string Name, string Value)> BuildProperties,
        IReadOnlyList<Located> VerifiedMembers,
        IReadOnlyList<Located> PureAxioms,
        IReadOnlyList<Located> TrustedModuleInitializers,
        IReadOnlyList<Located> Unverifiable,
        string? ClausesJson,
        string? LockJson);

    /// <summary>Build properties that change how code is checked; attest proves with the project's own values.</summary>
    private static readonly string[] CheckingPropertyNames =
    [
        "VerifiableClosedEnums",
        "VerifiableNonDefaultImmutableArrays",
        "VerifiableRequireOneAnswer",
        "VerifiableMaxSpecClauses",
        InboundBoundaryProperty,
    ];

    private const string InboundBoundaryProperty = "VerifiableEnforceInboundBoundary";

    /// <summary>
    /// The project's opt-in to the inbound boundary, for <c>check</c> to report <c>VER008</c> where its build does, or null.
    /// </summary>
    internal static IReadOnlyDictionary<string, string>? InboundBoundaryOf(string? project)
    {
        if (project is null) return null;
        var full = Path.GetFullPath(project);
        if (Directory.Exists(full))
        {
            var files = Directory.GetFiles(full, "*.csproj");
            if (files.Length == 1) full = files[0];
        }

        var settings = BuildSettings.Read(full, Path.GetFileName(full), Path.GetDirectoryName(full)!, []);
        return settings.CheckingProperties.TryGetValue(InboundBoundaryProperty, out var value)
            ? new Dictionary<string, string>(StringComparer.Ordinal) { [InboundBoundaryProperty] = value }
            : null;
    }

    public static Result Run(string target, string? z3Path, int? rlimit)
    {
        var full = Path.GetFullPath(target);
        string root;
        var projects = new List<string>();
        var skipped = new List<(string Project, string Reason)>();
        if (File.Exists(full) && (full.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) || full.EndsWith(".slnf", StringComparison.OrdinalIgnoreCase)))
        {
            root = Path.GetDirectoryName(full)!;
            foreach (var proj in full.EndsWith(".slnf", StringComparison.OrdinalIgnoreCase) ? SolutionFilterProjects(full) : SolutionProjects(full))
            {
                if (!File.Exists(proj)) skipped.Add((Rel(proj, root), "the project file does not exist"));
                else if (IsTestProject(proj)) skipped.Add((Rel(proj, root), "a test project (it references Microsoft.NET.Test.Sdk or sets IsTestProject)"));
                else projects.Add(proj);
            }
        }
        else if (File.Exists(full) && full.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
        {
            root = Path.GetDirectoryName(full)!;
            projects.Add(full);
        }
        else if (Directory.Exists(full))
        {
            root = full;
            var csprojs = Directory.GetFiles(full, "*.csproj", SearchOption.TopDirectoryOnly).OrderBy(p => p, StringComparer.Ordinal).ToList();
            if (csprojs.Count > 1)
            {
                return InputError($"Multiple .csproj files found in '{full}'. Pass the exact .csproj or a .sln.");
            }
            projects.Add(csprojs.Count == 1 ? csprojs[0] : full);
        }
        else
        {
            return InputError($"Project, solution or directory not found: '{full}'.");
        }

        if (projects.Count == 0)
        {
            return InputError($"'{full}' lists no project to attest.");
        }

        var findings = new List<Finding>();
        var attested = new List<ProjectAttestation>();
        foreach (var project in projects)
        {
            var one = AttestProject(project, root, z3Path, rlimit, findings);
            if (one is not null) attested.Add(one);
        }

        var solver = NativeTools.Locate(NativeTools.Z3, z3Path);
        string? solverSha = null;
        if (solver.Path is not null)
        {
            var identity = Verifiable.Analyzers.Smt.Z3SolverRunner.Z3ContentIdentity(solver.Path);
            solverSha = identity.StartsWith("z3-sha256:", StringComparison.Ordinal) ? identity.Substring("z3-sha256:".Length) : null;
        }
        else
        {
            findings.Add(new Finding("solverMissing", "VER104", Rel(full, root), null, 0, "Z3 was not found, so nothing could be proved. Run `verifiable-query tools install z3`."));
        }

        var outcome = Outcome(findings);
        var sortedFindings = findings
            .Distinct()
            .OrderBy(f => f.Project, StringComparer.Ordinal)
            .ThenBy(f => f.File ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(f => f.Line)
            .ThenBy(f => f.Id, StringComparer.Ordinal)
            .ThenBy(f => f.Kind, StringComparer.Ordinal)
            .ThenBy(f => f.Message, StringComparer.Ordinal)
            .ToList();

        var assemblies = ToolAssemblies();
        var digest = SubjectDigest(assemblies, solver.InstalledVersion, solverSha, attested);
        var json = AgentOutput.Envelope("attest", "attest", outcome, true, w =>
        {
            w.WriteString("target", Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
            w.WriteStartObject("tool");
            w.WriteString("name", "Verifiable.NET");
            w.WriteString("version", Program.ToolVersion());
            w.WriteStartArray("assemblies");
            foreach (var (name, version, sha) in assemblies)
            {
                w.WriteStartObject();
                w.WriteString("name", name);
                w.WriteString("version", version);
                w.WriteString("sha256", sha);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();

            w.WriteStartObject("solver");
            w.WriteString("name", "z3");
            AgentOutput.StringOrNull(w, "version", solver.InstalledVersion);
            AgentOutput.StringOrNull(w, "sha256", solverSha);
            w.WriteEndObject();

            w.WriteStartArray("projects");
            foreach (var p in attested) WriteProject(w, p);
            w.WriteEndArray();

            w.WriteStartArray("skippedProjects");
            foreach (var (project, reason) in skipped.OrderBy(s => s.Project, StringComparer.Ordinal))
            {
                w.WriteStartObject();
                w.WriteString("project", project);
                w.WriteString("reason", reason);
                w.WriteEndObject();
            }
            w.WriteEndArray();

            w.WriteStartArray("findings");
            foreach (var f in sortedFindings)
            {
                w.WriteStartObject();
                w.WriteString("kind", f.Kind);
                w.WriteString("id", f.Id);
                w.WriteString("project", f.Project);
                AgentOutput.StringOrNull(w, "file", f.File);
                w.WriteNumber("line", f.Line);
                w.WriteString("message", f.Message);
                w.WriteEndObject();
            }
            w.WriteEndArray();

            w.WriteString("subjectDigest", digest);
        });

        var problems = sortedFindings
            .Select(f => $"{f.Kind} {f.Id}: {(f.File is null ? f.Project : $"{f.File}:{f.Line}")}: {f.Message}")
            .ToList();
        return new Result((int)outcome, json, problems);
    }

    private static Result InputError(string message)
    {
        var json = AgentOutput.Envelope("attest", "attest", AgentOutcome.InputError, true, w =>
        {
            w.WriteStartObject("error");
            w.WriteString("message", message);
            w.WriteEndObject();
        });
        return new Result((int)AgentOutcome.InputError, json, [message]);
    }

    /// <summary>The worst outcome: code that does not compile, then a missing solver, then anything refuted, then undecided.</summary>
    private static AgentOutcome Outcome(IReadOnlyList<Finding> findings)
    {
        if (findings.Any(f => f.Kind == "compileError")) return AgentOutcome.InputError;
        if (findings.Any(f => f.Kind == "solverMissing")) return AgentOutcome.ToolMissing;
        if (findings.Any(f => f.Kind != "undecided")) return AgentOutcome.Refuted;
        if (findings.Count > 0) return AgentOutcome.Undecided;
        return AgentOutcome.Proved;
    }

    private static ProjectAttestation? AttestProject(string project, string root, string? z3Path, int? rlimit, List<Finding> findings)
    {
        var projectName = Rel(project, root);
        var projectDir = Directory.Exists(project) ? project : Path.GetDirectoryName(project)!;
        var load = WorkspaceLoader.Load(project, Array.Empty<string>(), null);
        if (load.ErrorMessage is not null || load.Compilation is null)
        {
            findings.Add(new Finding("compileError", "load", projectName, null, 0, load.ErrorMessage ?? "The sources could not be loaded."));
            return null;
        }

        var settings = BuildSettings.Read(project, projectName, root, findings);
        var compilation = load.Compilation;
        if (load.CompilationErrors.Count > 0)
        {
            foreach (var d in load.CompilationErrors)
            {
                var (file, line) = Where(d.Location, root);
                findings.Add(new Finding("compileError", d.Id, projectName, file, line, d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)));
            }
        }
        else
        {
            var additional = ClauseScope.AdditionalFiles(project, Array.Empty<string>(), null);
            var suppressed = new List<Diagnostic>();
            var report = ElmCheckEngine.CheckCompilation(
                compilation, load.CompilationErrors, z3Path, includeWarnings: true, scope: null, timeoutMs: null,
                generatorDiagnostics: load.GeneratorDiagnostics, additionalFiles: additional, rlimit: rlimit,
                buildProperties: settings.CheckingProperties, suppressedSink: suppressed);

            foreach (var d in report.Diagnostics)
            {
                // VER107 comes from the audit below, which sees the project's own configuration.
                if (d.RuleId == SuppressionKernel.AuditId) continue;
                var kind = KindOf(d.RuleId, d.Severity);
                if (kind is null) continue;
                var file = string.IsNullOrEmpty(d.FilePath) ? null : Rel(d.FilePath, root);
                findings.Add(new Finding(kind, d.RuleId, projectName, file, d.FilePath.Length == 0 ? 0 : d.Line, d.Summary));
            }

            foreach (var d in suppressed.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal)))
            {
                var (file, line) = Where(d.Location, root);
                findings.Add(new Finding("suppression", d.Id, projectName, file, line,
                    $"{d.Id} is reported here but suppressed (a #pragma, a [SuppressMessage] or a suppressor): {FirstLine(d.GetMessage(System.Globalization.CultureInfo.InvariantCulture))}"));
            }

            settings.ReportAuditSettings(
                compilation.SyntaxTrees.Select(t => t.FilePath).Where(p => !string.IsNullOrEmpty(p) && File.Exists(p)),
                projectName,
                findings);
            foreach (var d in Audit(compilation, settings))
            {
                var (file, line) = Where(d.Location, root);
                findings.Add(new Finding("suppression", d.Id, projectName, file, line, FirstLine(d.GetMessage(System.Globalization.CultureInfo.InvariantCulture))));
            }
        }

        var sources = compilation.SyntaxTrees
            .Where(t => !string.IsNullOrEmpty(t.FilePath) && File.Exists(t.FilePath))
            .Select(t => (Path: Rel(t.FilePath, root), Sha256: Sha256File(t.FilePath)))
            .Distinct()
            .OrderBy(s => s.Path, StringComparer.Ordinal)
            .ToList();

        var (verified, axioms, unverifiable) = Inventory(compilation, root);

        string? clausesJson = null;
        var manifest = Directory.Exists(projectDir)
            ? Directory.EnumerateFiles(projectDir).OrderBy(f => f, StringComparer.Ordinal).FirstOrDefault(ClauseManifest.IsManifestPath)
            : null;
        if (manifest is not null && load.CompilationErrors.Count == 0)
        {
            var clauses = ClauseReport.Build(compilation, root, manifest);
            if (clauses.ErrorMessage is not null)
            {
                findings.Add(new Finding("uncoveredClause", "manifest", projectName, Rel(manifest, root), 0, clauses.ErrorMessage));
            }
            else
            {
                clausesJson = ClauseSummary(clauses.Json, Rel(manifest, root), Sha256File(manifest), projectName, findings);
            }
        }

        string? lockJson = null;
        var lockPath = Path.Combine(projectDir, ContractLockFile.FileName);
        if (File.Exists(lockPath))
        {
            var parsed = ContractLockFile.Parse(File.ReadAllText(lockPath));
            if (parsed.Errors.Count > 0)
            {
                foreach (var e in parsed.Errors)
                {
                    findings.Add(new Finding("lockMismatch", "lock", projectName, Rel(lockPath, root), 0, e.Message));
                }
            }

            lockJson = AgentOutput.Write(false, w =>
            {
                w.WriteStartObject();
                w.WriteString("file", Rel(lockPath, root));
                w.WriteString("sha256", Sha256File(lockPath));
                w.WriteStartArray("entries");
                foreach (var e in parsed.Entries.OrderBy(e => e.Symbol, StringComparer.Ordinal))
                {
                    w.WriteStartObject();
                    w.WriteString("symbol", e.Symbol);
                    w.WriteString("hash", e.Hash);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });
        }

        return new ProjectAttestation(projectName, sources, settings.CheckingProperties.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => (p.Key, p.Value)).ToList(),
            verified, axioms, TrustedInitializers(compilation, root), unverifiable, clausesJson, lockJson);
    }

    /// <summary>What a diagnostic of the in-process check means for the attestation; null when it does not count against it.</summary>
    private static string? KindOf(string id, string severity)
    {
        if (id.StartsWith("CS", StringComparison.Ordinal)) return severity == "error" ? "compileError" : null;
        if (id == "VER104") return "solverMissing";
        if (id is "VER103" or "VER106") return "undecided";
        if (id == "VER408") return "hole";
        if (id is "VER405" or "VER406" or "VER407") return "lockMismatch";
        if (id == "VER402") return "uncoveredClause";
        if (severity != "error") return null;
        if (id.StartsWith("VER1", StringComparison.Ordinal)) return "proofFailure";
        return "error";
    }

    /// <summary>
    /// Runs the <c>VER107</c> audit over the project's own configuration: its <c>&lt;NoWarn&gt;</c>, ruleset and
    /// analyzer config files, with <c>VER107</c> itself pinned to an error so the configuration cannot hide the audit.
    /// A setting of <c>VER107</c> itself is reported by <see cref="BuildSettings"/>.
    /// </summary>
    private static IEnumerable<Diagnostic> Audit(CSharpCompilation compilation, BuildSettings settings)
    {
        var specific = settings.SpecificOptions
            .Where(e => e.Key != SuppressionKernel.AuditId)
            .ToImmutableDictionary(e => e.Key, e => e.Value);
        var options = compilation.Options
            .WithSpecificDiagnosticOptions(specific)
            .WithSyntaxTreeOptionsProvider(new ConfigTreeOptions(settings.Configs));
        var audited = compilation.WithOptions(options);
        var analyzerOptions = new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty, new ConfigOptionsProvider(settings.Configs, settings.AuditProperties));
        var cwa = audited.WithAnalyzers(
            ImmutableArray.Create<DiagnosticAnalyzer>(new ProofSuppressionAuditor()),
            new CompilationWithAnalyzersOptions(analyzerOptions, null, concurrentAnalysis: false, logAnalyzerExecutionTime: false, reportSuppressedDiagnostics: true));
        return cwa.GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult()
            .Where(d => d.Id == SuppressionKernel.AuditId);
    }

    /// <summary>Every <c>[assembly: TrustedModuleInitializer]</c> mark: the method trusted by hand, and where.</summary>
    private static List<Located> TrustedInitializers(Compilation compilation, string root) =>
        RuntimeCalledCode.TrustMarks(compilation)
            .Where(m => m.At is not null)
            .Select(m =>
            {
                var (file, line) = Where(Location.Create(m.At!.SyntaxTree, m.At.Span), root);
                return new Located(m.Method, file ?? string.Empty, line);
            })
            .OrderBy(m => m.Symbol, StringComparer.Ordinal)
            .ToList();

    private static (List<Located> Verified, List<Located> Axioms, List<Located> Unverifiable) Inventory(Compilation compilation, string root)
    {
        var verified = new SortedDictionary<string, Located>(StringComparer.Ordinal);
        var axioms = new SortedDictionary<string, Located>(StringComparer.Ordinal);
        var unverifiable = new SortedDictionary<string, Located>(StringComparer.Ordinal);

        void Visit(INamespaceOrTypeSymbol container)
        {
            foreach (var member in container.GetMembers())
            {
                if (member is INamespaceOrTypeSymbol nested)
                {
                    if (member is INamedTypeSymbol type && IsInSource(type))
                    {
                        Classify(type);
                    }
                    Visit(nested);
                    continue;
                }

                if (member.IsImplicitlyDeclared || !IsInSource(member)) continue;
                if (member is IMethodSymbol { MethodKind: MethodKind.PropertyGet or MethodKind.PropertySet or MethodKind.EventAdd or MethodKind.EventRemove }) continue;
                if (member is not (IMethodSymbol or IPropertySymbol)) continue;
                Classify(member);
                if (VerifiableSymbolHelpers.HasAttribute(member, VerifiableSymbolHelpers.PureAxiomAttr) || member is not IMethodSymbol) continue;
                if (VerifiableSymbolHelpers.IsProved(member) && !VerifiableSymbolHelpers.IsExemptGeneratedCode(member))
                {
                    Add(verified, member);
                }
            }
        }

        void Classify(ISymbol symbol)
        {
            if (VerifiableSymbolHelpers.HasAttribute(symbol, VerifiableSymbolHelpers.PureAxiomAttr)) Add(axioms, symbol);
            if (VerifiableSymbolHelpers.HasAttribute(symbol, VerifiableSymbolHelpers.UnverifiableAttr)) Add(unverifiable, symbol);
        }

        bool IsInSource(ISymbol symbol) =>
            symbol.Locations.Any(l => l.IsInSource && l.SourceTree is { } t && !VerifiableSymbolHelpers.IsVerifiableGeneratorOutput(t) && File.Exists(t.FilePath));

        void Add(SortedDictionary<string, Located> into, ISymbol symbol)
        {
            var id = symbol.GetDocumentationCommentId() ?? symbol.ToDisplayString();
            if (into.ContainsKey(id)) return;
            var loc = symbol.Locations.First(l => l.IsInSource);
            var (file, line) = Where(loc, root);
            into[id] = new Located(id, file ?? string.Empty, line);
        }

        Visit(compilation.Assembly.GlobalNamespace);
        return (verified.Values.ToList(), axioms.Values.ToList(), unverifiable.Values.ToList());
    }

    /// <summary>The clause coverage: the manifest, each clause and how many checked constructs carry it, and the uncovered ones.</summary>
    private static string ClauseSummary(string clauseJson, string manifest, string manifestSha, string project, List<Finding> findings)
    {
        using var doc = JsonDocument.Parse(clauseJson);
        var uncovered = doc.RootElement.GetProperty("uncoveredClauses").EnumerateArray().Select(e => e.GetString()!).ToList();
        foreach (var id in uncovered)
        {
            findings.Add(new Finding("uncoveredClause", "VER402", project, manifest, 0, $"Clause {id} is in the manifest, but no checked contract, type rule or [Clause] record carries it."));
        }

        return AgentOutput.Write(false, w =>
        {
            w.WriteStartObject();
            w.WriteString("manifest", manifest);
            w.WriteString("sha256", manifestSha);
            w.WriteStartArray("clauses");
            foreach (var c in doc.RootElement.GetProperty("clauses").EnumerateArray())
            {
                w.WriteStartObject();
                w.WriteString("id", c.GetProperty("id").GetString());
                w.WriteNumber("constructs", c.GetProperty("constructs").GetArrayLength());
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteStartArray("uncovered");
            foreach (var id in uncovered) w.WriteStringValue(id);
            w.WriteEndArray();
            w.WriteEndObject();
        });
    }

    private static void WriteProject(Utf8JsonWriter w, ProjectAttestation p)
    {
        w.WriteStartObject();
        w.WriteString("project", p.Project);
        w.WriteStartArray("sources");
        foreach (var (path, sha) in p.Sources)
        {
            w.WriteStartObject();
            w.WriteString("path", path);
            w.WriteString("sha256", sha);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("buildProperties");
        foreach (var (name, value) in p.BuildProperties)
        {
            w.WriteStartObject();
            w.WriteString("name", name);
            w.WriteString("value", value);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        WriteLocated(w, "verifiedMethods", p.VerifiedMembers);
        WriteLocated(w, "pureAxioms", p.PureAxioms);
        WriteLocated(w, "trustedModuleInitializers", p.TrustedModuleInitializers);
        WriteLocated(w, "unverifiable", p.Unverifiable);
        AgentOutput.RawOrNull(w, "clauses", p.ClausesJson);
        AgentOutput.RawOrNull(w, "lock", p.LockJson);
        w.WriteEndObject();
    }

    private static void WriteLocated(Utf8JsonWriter w, string name, IReadOnlyList<Located> items)
    {
        w.WriteStartArray(name);
        foreach (var item in items)
        {
            w.WriteStartObject();
            w.WriteString("symbol", item.Symbol);
            w.WriteString("file", item.File);
            w.WriteNumber("line", item.Line);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>The Verifiable.NET assemblies this run used, with their versions and SHA-256s.</summary>
    private static List<(string Name, string Version, string Sha256)> ToolAssemblies()
    {
        var list = new List<(string, string, string)>();
        foreach (var asm in new[]
                 {
                     typeof(Program).Assembly,
                     typeof(VerifiableGatekeeperAnalyzer).Assembly,
                     typeof(Verifiable.Contracts.VerifiableAttribute).Assembly,
                     typeof(Verifiable.Generators.TypeAliasGenerator).Assembly,
                 }.Distinct())
        {
            var name = asm.GetName().Name ?? "unknown";
            var informational = System.Reflection.CustomAttributeExtensions
                .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(asm)?.InformationalVersion;
            var version = informational ?? asm.GetName().Version?.ToString() ?? "0.0.0";
            var plus = version.IndexOf('+');
            if (plus >= 0) version = version.Substring(0, plus);
            var sha = !string.IsNullOrEmpty(asm.Location) && File.Exists(asm.Location) ? Sha256File(asm.Location) : "unknown";
            list.Add((name, version, sha));
        }

        return list.OrderBy(a => a.Item1, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// One SHA-256 over what was attested: the tool and solver hashes, then each project's sources, checking properties
    /// and lock and clause summaries, in a fixed order. Equal digests mean the same inputs were verified by the same tools.
    /// </summary>
    private static string SubjectDigest(
        IReadOnlyList<(string Name, string Version, string Sha256)> assemblies,
        string? solverVersion,
        string? solverSha,
        IReadOnlyList<ProjectAttestation> projects)
    {
        var sb = new StringBuilder();
        foreach (var (name, version, sha) in assemblies) sb.Append("tool\t").Append(name).Append('\t').Append(version).Append('\t').Append(sha).Append('\n');
        sb.Append("solver\tz3\t").Append(solverVersion ?? "-").Append('\t').Append(solverSha ?? "-").Append('\n');
        foreach (var p in projects)
        {
            sb.Append("project\t").Append(p.Project).Append('\n');
            foreach (var (path, sha) in p.Sources) sb.Append("source\t").Append(path).Append('\t').Append(sha).Append('\n');
            foreach (var (name, value) in p.BuildProperties) sb.Append("property\t").Append(name).Append('\t').Append(value).Append('\n');
            sb.Append("clauses\t").Append(p.ClausesJson ?? "-").Append('\n');
            sb.Append("lock\t").Append(p.LockJson ?? "-").Append('\n');
        }

        return "sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }

    private static IEnumerable<string> SolutionProjects(string sln)
    {
        var dir = Path.GetDirectoryName(sln)!;
        var pattern = new Regex("^Project\\(\"\\{[^}]*\\}\"\\)\\s*=\\s*\"[^\"]*\"\\s*,\\s*\"([^\"]+\\.csproj)\"", RegexOptions.Multiline);
        return pattern.Matches(File.ReadAllText(sln))
            .Select(m => Path.GetFullPath(Path.Combine(dir, m.Groups[1].Value.Replace('\\', Path.DirectorySeparatorChar))))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>The projects of a solution filter (.slnf): the paths its <c>solution.projects</c> lists, relative to the solution it filters.</summary>
    private static IEnumerable<string> SolutionFilterProjects(string slnf)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(slnf));
        var solution = doc.RootElement.GetProperty("solution");
        var solutionPath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(slnf)!, solution.GetProperty("path").GetString()!.Replace('\\', Path.DirectorySeparatorChar)));
        var dir = Path.GetDirectoryName(solutionPath)!;
        return solution.GetProperty("projects").EnumerateArray()
            .Select(p => Path.GetFullPath(Path.Combine(dir, p.GetString()!.Replace('\\', Path.DirectorySeparatorChar))))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();
    }

    private static bool IsTestProject(string csproj)
    {
        var doc = XDocument.Load(csproj);
        return doc.Descendants().Any(e =>
            (e.Name.LocalName == "IsTestProject" && e.Value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase)) ||
            (e.Name.LocalName == "PackageReference" && string.Equals(e.Attribute("Include")?.Value, "Microsoft.NET.Test.Sdk", StringComparison.OrdinalIgnoreCase)));
    }

    private static (string? File, int Line) Where(Location location, string root)
    {
        if (!location.IsInSource) return (null, 0);
        var span = location.GetLineSpan();
        return (string.IsNullOrEmpty(span.Path) ? null : Rel(span.Path, root), span.StartLinePosition.Line + 1);
    }

    private static string Rel(string path, string root)
    {
        var rel = Path.GetRelativePath(root, Path.GetFullPath(path));
        return rel.Replace('\\', '/');
    }

    private static string Sha256File(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static string FirstLine(string text)
    {
        var normalized = text.Replace("\r\n", "\n");
        var nl = normalized.IndexOf('\n');
        return (nl < 0 ? normalized : normalized.Substring(0, nl)).Trim();
    }

    /// <summary>
    /// The project's build configuration as far as checking goes, read from its project file, the
    /// <c>Directory.Build.props</c> / <c>.targets</c> files above it, its ruleset and its analyzer config files.
    /// Settings that switch off or weaken a check become findings.
    /// </summary>
    private sealed class BuildSettings
    {
        public Dictionary<string, string> CheckingProperties { get; } = new(StringComparer.Ordinal);

        /// <summary>Build properties the audit reads (<c>VerifiableScope</c>).</summary>
        public Dictionary<string, string> AuditProperties { get; } = new(StringComparer.Ordinal);

        /// <summary><c>&lt;NoWarn&gt;</c> and ruleset entries, as the compiler would apply them.</summary>
        public Dictionary<string, ReportDiagnostic> SpecificOptions { get; } = new(StringComparer.Ordinal);

        public AnalyzerConfigSet? Configs { get; private set; }

        public static BuildSettings Read(string project, string projectName, string root, List<Finding> findings)
        {
            var settings = new BuildSettings();
            var projectDir = Directory.Exists(project) ? project : Path.GetDirectoryName(project)!;
            var msbuildFiles = new List<string>();
            for (var dir = new DirectoryInfo(projectDir); dir is not null; dir = dir.Parent)
            {
                foreach (var name in new[] { "Directory.Build.targets", "Directory.Build.props" })
                {
                    var path = Path.Combine(dir.FullName, name);
                    if (File.Exists(path)) msbuildFiles.Add(path);
                }
            }
            msbuildFiles.Reverse(); // outermost first, as MSBuild imports them
            if (File.Exists(project)) msbuildFiles.Add(project);

            var configFiles = new List<string>();
            foreach (var file in msbuildFiles)
            {
                XDocument doc;
                try
                {
                    doc = XDocument.Load(file, LoadOptions.SetLineInfo);
                }
                catch (System.Xml.XmlException ex)
                {
                    findings.Add(new Finding("compileError", "msbuild", projectName, Rel(file, root), 0, $"The file cannot be read as XML: {ex.Message}"));
                    continue;
                }

                var fileDir = Path.GetDirectoryName(file)!;
                foreach (var e in doc.Descendants())
                {
                    var name = e.Name.LocalName;
                    var value = e.HasElements ? string.Empty : e.Value.Trim();
                    var line = ((System.Xml.IXmlLineInfo)e).LineNumber;
                    void Add(string id, string message) =>
                        findings.Add(new Finding("suppression", id, projectName, Rel(file, root), line, message));

                    switch (name)
                    {
                        case "RunAnalyzers" or "RunAnalyzersDuringBuild" when value.Equals("false", StringComparison.OrdinalIgnoreCase):
                            Add(name, $"<{name}>false</{name}> switches every analyzer off in the build, so the build checks nothing that attest proved.");
                            break;
                        case "NoWarn":
                            foreach (var id in Ids(value))
                            {
                                settings.SpecificOptions[id] = ReportDiagnostic.Suppress;
                                if (id == SuppressionKernel.AuditId)
                                {
                                    Add(id, "<NoWarn> switches off VER107, the report of weakened proof checks.");
                                }
                            }
                            break;
                        case "CodeAnalysisRuleSet" when value.Length > 0 && !value.Contains("$(", StringComparison.Ordinal):
                            var ruleset = Path.GetFullPath(Path.Combine(fileDir, value));
                            if (File.Exists(ruleset))
                            {
                                RuleSet.GetDiagnosticOptionsFromRulesetFile(ruleset, out var fromRuleset);
                                foreach (var (id, report) in fromRuleset.Where(r => r.Key.StartsWith("VER", StringComparison.Ordinal)))
                                {
                                    settings.SpecificOptions[id] = report;
                                    if (id == SuppressionKernel.AuditId && report != ReportDiagnostic.Error && report != ReportDiagnostic.Default)
                                    {
                                        Add(id, $"The ruleset {Rel(ruleset, root)} lowers VER107, the report of weakened proof checks.");
                                    }
                                }
                            }
                            break;
                        case ProofSuppressionAuditor.AllowWeakenedProofsProperty when IsTrue(value):
                            Add(name, $"<{name}>true</{name}> turns VER107, the report of weakened proof checks, into a warning.");
                            break;
                        case "VerifiableAllowMissingZ3" when IsTrue(value):
                            Add(name, "<VerifiableAllowMissingZ3>true</VerifiableAllowMissingZ3> lets the build pass without proving anything when Z3 is missing.");
                            break;
                        case ProofSuppressionAuditor.ScopeProperty when value.Length > 0:
                            settings.AuditProperties[name] = value;
                            break;
                        case "EditorConfigFiles" or "GlobalAnalyzerConfigFiles":
                            foreach (var part in (e.Attribute("Include")?.Value ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries))
                            {
                                var path = Path.GetFullPath(Path.Combine(fileDir, part.Trim()));
                                if (File.Exists(path)) configFiles.Add(path);
                            }
                            break;
                        default:
                            if (CheckingPropertyNames.Contains(name, StringComparer.Ordinal) && value.Length > 0 && !value.Contains("$(", StringComparison.Ordinal))
                            {
                                settings.CheckingProperties[name] = value;
                            }
                            break;
                    }
                }
            }

            // .editorconfig and .globalconfig files from the project folder up, as the SDK finds them.
            for (var dir = new DirectoryInfo(projectDir); dir is not null; dir = dir.Parent)
            {
                foreach (var name in new[] { ".editorconfig", ".globalconfig" })
                {
                    var path = Path.Combine(dir.FullName, name);
                    if (File.Exists(path)) configFiles.Add(path);
                }
            }

            var configs = configFiles.Distinct(StringComparer.Ordinal)
                .Select(path => AnalyzerConfig.Parse(File.ReadAllText(path), path))
                .ToList();
            if (configs.Count > 0)
            {
                settings.Configs = AnalyzerConfigSet.Create(configs);
            }

            return settings;
        }

        /// <summary>
        /// A setting of <c>VER107</c> itself in the analyzer config files (a global one, or one that covers a source
        /// file), or of the category or all-analyzer severity it falls under. The audit runs with <c>VER107</c> pinned to
        /// an error, so it cannot see these.
        /// </summary>
        public void ReportAuditSettings(IEnumerable<string> sourcePaths, string projectName, List<Finding> findings)
        {
            if (Configs is null) return;
            var id = SuppressionKernel.AuditId;
            var keys = new[] { "dotnet_analyzer_diagnostic.category-verifiable.audit.severity", "dotnet_analyzer_diagnostic.severity" };

            void Check(string where, AnalyzerConfigOptionsResult options)
            {
                if (options.TreeOptions.TryGetValue(id, out var report))
                {
                    if (report is not (ReportDiagnostic.Error or ReportDiagnostic.Default))
                    {
                        findings.Add(new Finding("suppression", id, projectName, null, 0,
                            $"An analyzer config sets `dotnet_diagnostic.{id}.severity` below error {where}, which lowers VER107, the report of weakened proof checks."));
                    }
                    return;
                }

                foreach (var key in keys)
                {
                    if (!options.AnalyzerOptions.TryGetValue(key, out var raw)) continue;
                    var severity = SuppressionKernel.ParseSeverity(raw.Trim().ToLowerInvariant());
                    if (severity is not (ConfiguredSeverity.Error or ConfiguredSeverity.Default))
                    {
                        findings.Add(new Finding("suppression", id, projectName, null, 0,
                            $"An analyzer config sets `{key} = {raw.Trim()}` {where}, which lowers VER107, the report of weakened proof checks."));
                    }
                    return;
                }
            }

            Check("for the whole project", Configs.GlobalConfigOptions);
            foreach (var path in sourcePaths.OrderBy(p => p, StringComparer.Ordinal))
            {
                Check($"for {Path.GetFileName(path)}", Configs.GetOptionsForSourcePath(path));
            }
        }

        private static bool IsTrue(string value) => value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase);

        private static IEnumerable<string> Ids(string value) =>
            value.Split(new[] { ';', ',', ' ', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(t => t.Trim().ToUpperInvariant())
                .Where(t => t.StartsWith("VER", StringComparison.Ordinal) && ProofSuppressionAuditor.IsGuarded(t))
                .Distinct(StringComparer.Ordinal);
    }

    /// <summary>The project's analyzer config files as the compiler would read them, with <c>VER107</c> pinned to an error.</summary>
    private sealed class ConfigTreeOptions(AnalyzerConfigSet? set) : SyntaxTreeOptionsProvider
    {
        public override GeneratedKind IsGenerated(SyntaxTree tree, CancellationToken cancellationToken) => GeneratedKind.Unknown;

        public override bool TryGetDiagnosticValue(SyntaxTree tree, string diagnosticId, CancellationToken cancellationToken, out ReportDiagnostic severity)
        {
            if (diagnosticId == SuppressionKernel.AuditId)
            {
                severity = ReportDiagnostic.Error;
                return true;
            }

            severity = ReportDiagnostic.Default;
            return set is not null && !string.IsNullOrEmpty(tree.FilePath) &&
                   set.GetOptionsForSourcePath(tree.FilePath).TreeOptions.TryGetValue(diagnosticId, out severity);
        }

        public override bool TryGetGlobalDiagnosticValue(string diagnosticId, CancellationToken cancellationToken, out ReportDiagnostic severity)
        {
            if (diagnosticId == SuppressionKernel.AuditId)
            {
                severity = ReportDiagnostic.Error;
                return true;
            }

            severity = ReportDiagnostic.Default;
            return set is not null && set.GlobalConfigOptions.TreeOptions.TryGetValue(diagnosticId, out severity);
        }
    }

    /// <summary>The analyzer options of the project's config files, and the build properties the audit reads.</summary>
    private sealed class ConfigOptionsProvider(AnalyzerConfigSet? set, IReadOnlyDictionary<string, string> buildProperties) : AnalyzerConfigOptionsProvider
    {
        private readonly AnalyzerConfigOptions _global = new Options(
            (set?.GlobalConfigOptions.AnalyzerOptions ?? ImmutableDictionary<string, string>.Empty)
                .SetItems(buildProperties.Select(p => new KeyValuePair<string, string>("build_property." + p.Key, p.Value))));

        public override AnalyzerConfigOptions GlobalOptions => _global;

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) =>
            set is null || string.IsNullOrEmpty(tree.FilePath)
                ? _global
                : new Options(set.GetOptionsForSourcePath(tree.FilePath).AnalyzerOptions);

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => _global;

        private sealed class Options(ImmutableDictionary<string, string> values) : AnalyzerConfigOptions
        {
            public override bool TryGetValue(string key, out string value)
            {
                if (values.TryGetValue(key, out var found))
                {
                    value = found;
                    return true;
                }

                value = string.Empty;
                return false;
            }
        }
    }
}
