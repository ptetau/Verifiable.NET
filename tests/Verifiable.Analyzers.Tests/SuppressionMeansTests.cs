using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Generators;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #330: a program cannot vouch for itself. Every means of hiding a diagnostic, against every Verifiable rule that guards a
/// proof, ends in a build that fails: the rule cannot be hidden without <c>VER110</c>, and nothing hides <c>VER110</c>.
/// </summary>
public class SuppressionMeansTests
{
    private const string Library = """
        namespace L;
        [Verifiable.Contracts.Verifiable] public static partial class Lib
        {
            public static int Get() => 7;
        }
        """;

    private sealed record Build(
        string Source,
        string? Extra = null,
        IReadOnlyDictionary<string, ReportDiagnostic>? Options = null,
        IReadOnlyDictionary<string, ReportDiagnostic>? Tree = null,
        IReadOnlyDictionary<string, ReportDiagnostic>? Global = null,
        IReadOnlyDictionary<string, string>? Config = null);

    private static string Attr(string id, string target = "assembly", string name = "SuppressMessage", string named = "") =>
        string.Concat(new[] { id, "VER107", "VER110" }.Distinct(StringComparer.Ordinal)
            .Select(i => $"[{target}: System.Diagnostics.CodeAnalysis.{name}(\"V\", \"{i}\"{named})]\n"));

    private static string OnSymbol(string id, string name, string at) =>
        Library.Replace(at, $"[System.Diagnostics.CodeAnalysis.{name}(\"V\", \"{id}\")] {at}", StringComparison.Ordinal);

    private static Dictionary<string, ReportDiagnostic> Each(string id, ReportDiagnostic level) =>
        new(StringComparer.Ordinal) { [id] = level, ["VER107"] = level, ["VER110"] = level };

    private static Build Means(string means, string id)
    {
        var category = ProofSuppressionAuditor.AllDescriptors.First(d => d.Id == id).Category.ToLowerInvariant();
        return means switch
        {
            "assembly attribute" => new(Attr(id) + Library),
            "module attribute" => new(Attr(id, "module") + Library),
            "assembly attribute, member target" => new(Attr(id, named: ", Scope = \"member\", Target = \"~M:L.Lib.Get~System.Int32\"") + Library),
            "assembly attribute, module scope" => new(Attr(id, named: ", Scope = \"module\"") + Library),
            "assembly attribute, namespace scope" => new(Attr(id, named: ", Scope = \"namespaceanddescendants\", Target = \"~N:L\"") + Library),
            "global suppressions file" => new(Library, Extra: Attr(id)),
            "unconditional assembly attribute" => new(Attr(id, name: "UnconditionalSuppressMessage") + Library),
            "type attribute" => new(OnSymbol(id, "SuppressMessage", "public static partial class")),
            "member attribute" => new(OnSymbol(id, "SuppressMessage", "public static int")),
            "unconditional member attribute" => new(OnSymbol(id, "UnconditionalSuppressMessage", "public static int")),
            "pragma" => new($"#pragma warning disable {id}, VER107, VER110\n" + Library),
            "bare pragma" => new("#pragma warning disable\n" + Library),
            "NoWarn" => new(Library, Options: Each(id, ReportDiagnostic.Suppress)),
            "ruleset" => new(Library, Options: Each(id, ReportDiagnostic.Warn)),
            "editorconfig" => new(Library, Tree: Each(id, ReportDiagnostic.Suppress)),
            "globalconfig" => new(Library, Global: Each(id, ReportDiagnostic.Suppress)),
            "category severity" => new(Library, Config: new Dictionary<string, string>(StringComparer.Ordinal) { [$"dotnet_analyzer_diagnostic.category-{category}.severity"] = "none" }),
            "bulk severity" => new(Library, Config: new Dictionary<string, string>(StringComparer.Ordinal) { ["dotnet_analyzer_diagnostic.severity"] = "none" }),
            _ => throw new ArgumentOutOfRangeException(nameof(means)),
        };
    }

    private static async Task<ImmutableArray<Diagnostic>> Analyze(Build build, params MetadataReference[] references)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Preview);
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            .WithSpecificDiagnosticOptions(build.Options ?? new Dictionary<string, ReportDiagnostic>(StringComparer.Ordinal))
            .WithSyntaxTreeOptionsProvider(new TreeOptions(build.Tree, build.Global));
        var trees = new List<SyntaxTree> { CSharpSyntaxTree.ParseText(build.Source, parse, path: "Lib.cs") };
        if (build.Extra is { } extra)
        {
            trees.Add(CSharpSyntaxTree.ParseText(extra, parse, path: "GlobalSuppressions.cs"));
        }

        var compilation = CSharpCompilation.Create("Means", trees, AnalyzerTestHarness.CollectDefaultReferences(references), options);
        var analyzers = new CompilationWithAnalyzersOptions(
            new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty, new Config(build.Config ?? new Dictionary<string, string>(StringComparer.Ordinal))),
            onAnalyzerException: null, concurrentAnalysis: false, logAnalyzerExecutionTime: false, reportSuppressedDiagnostics: true);
        return await compilation.WithAnalyzers([new ProofSuppressionAuditor()], analyzers).GetAllDiagnosticsAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private static bool Fails(ImmutableArray<Diagnostic> diagnostics) =>
        diagnostics.Any(d => string.Equals(d.Id, "VER110", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error && !d.IsSuppressed);

    [Theory]
    [InlineData("assembly attribute")]
    [InlineData("module attribute")]
    [InlineData("assembly attribute, member target")]
    [InlineData("assembly attribute, module scope")]
    [InlineData("assembly attribute, namespace scope")]
    [InlineData("global suppressions file")]
    [InlineData("unconditional assembly attribute")]
    [InlineData("type attribute")]
    [InlineData("member attribute")]
    [InlineData("unconditional member attribute")]
    [InlineData("pragma")]
    [InlineData("bare pragma")]
    [InlineData("NoWarn")]
    [InlineData("ruleset")]
    [InlineData("editorconfig")]
    [InlineData("globalconfig")]
    [InlineData("category severity")]
    [InlineData("bulk severity")]
    public async Task NoMeansHidesAGuardedRule(string means)
    {
        var built = new List<string>();
        foreach (var id in ProofSuppressionAuditor.GuardedIds)
        {
            if (!Fails(await Analyze(Means(means, id)).ConfigureAwait(true)))
            {
                built.Add(id);
            }
        }

        Assert.True(built.Count == 0, $"{means} hides these rules and the build passes: {string.Join(", ", built)}");
    }

    /// <summary>Roslyn lets no <c>DiagnosticSuppressor</c> hide a diagnostic whose default is an error, so every guarded rule must be one.</summary>
    [Fact]
    public void ADiagnosticSuppressor_CanReachNoGuardedError()
    {
        var reachable = ProofSuppressionAuditor.AllDescriptors
            .Where(d => ProofSuppressionAuditor.GuardedIds.Contains(d.Id, StringComparer.Ordinal) && d.DefaultSeverity != DiagnosticSeverity.Error)
            .Select(d => d.Id);
        Assert.Equal(["VER106"], reachable, StringComparer.Ordinal);
    }

    /// <summary>A second referenced library that declares the metadata attribute must not switch <c>VER110</c> off.</summary>
    [Fact]
    public async Task ALookAlikeOfTheMetadataAttributeInAReference_DoesNotSwitchVer110Off()
    {
        var lookAlike = CSharpCompilation.Create(
            "LookAlike",
            [CSharpSyntaxTree.ParseText("namespace Verifiable.Contracts { public sealed class VerifiableContractMetadataAttribute : System.Attribute { } }")],
            AnalyzerTestHarness.CollectDefaultReferences(extraReferences: null),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var diagnostics = await Analyze(Means("pragma", "VER102"), lookAlike.ToMetadataReference()).ConfigureAwait(true);
        Assert.True(Fails(diagnostics), string.Join('\n', diagnostics));
    }

    /// <summary>A file posing as a generator's output is left out of the audit, so <c>VER108</c>, its report, cannot be hidden.</summary>
    [Theory]
    [InlineData("#pragma warning disable\n", ReportDiagnostic.Default)]
    [InlineData("#pragma warning disable VER108\n", ReportDiagnostic.Default)]
    [InlineData("", ReportDiagnostic.Suppress)]
    public void AForgedGeneratorFile_IsAnErrorThatCannotBeHidden(string pragma, ReportDiagnostic option)
    {
        foreach (var path in new[]
        {
            "obj/Verifiable.Generators/Verifiable.Generators.TypeAliasGenerator/Name.TypeAlias.g.cs",
            "obj/System.Text.RegularExpressions.Generator/System.Text.RegularExpressions.Generator.RegexGenerator/RegexGenerator.g.cs",
        })
        {
            var compilation = CSharpCompilation.Create(
                "Forged",
                [CSharpSyntaxTree.ParseText(pragma + "namespace F { class C { } }", path: path)],
                AnalyzerTestHarness.CollectDefaultReferences(extraReferences: null),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
                    .WithSpecificDiagnosticOptions(new Dictionary<string, ReportDiagnostic>(StringComparer.Ordinal) { ["VER108"] = option }));
            CSharpGeneratorDriver.Create(AnalyzerTestHarness.CreateLibraryGenerators(), optionsProvider: AnalyzerTestHarness.GeneratorOptions())
                .RunGeneratorsAndUpdateCompilation(compilation, out _, out var reported);
            var effective = CompilationWithAnalyzers.GetEffectiveDiagnostics(reported, compilation).ToList();
            Assert.True(effective.Exists(d => string.Equals(d.Id, "VER108", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error && !d.IsSuppressed), path);
        }
    }

    private sealed class TreeOptions(IReadOnlyDictionary<string, ReportDiagnostic>? perTree, IReadOnlyDictionary<string, ReportDiagnostic>? global) : SyntaxTreeOptionsProvider
    {
        public override GeneratedKind IsGenerated(SyntaxTree tree, CancellationToken cancellationToken) => GeneratedKind.Unknown;

        public override bool TryGetDiagnosticValue(SyntaxTree tree, string diagnosticId, CancellationToken cancellationToken, out ReportDiagnostic severity) =>
            Find(perTree, diagnosticId, out severity);

        public override bool TryGetGlobalDiagnosticValue(string diagnosticId, CancellationToken cancellationToken, out ReportDiagnostic severity) =>
            Find(global, diagnosticId, out severity);

        private static bool Find(IReadOnlyDictionary<string, ReportDiagnostic>? map, string id, out ReportDiagnostic severity)
        {
            severity = default;
            return map is not null && map.TryGetValue(id, out severity);
        }
    }

    private sealed class Config(IReadOnlyDictionary<string, string> values) : AnalyzerConfigOptionsProvider
    {
        private readonly Options _options = new(values);

        public override AnalyzerConfigOptions GlobalOptions => _options;

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => _options;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => _options;

        private sealed class Options(IReadOnlyDictionary<string, string> values) : AnalyzerConfigOptions
        {
            public override bool TryGetValue(string key, out string value)
            {
                var found = values.TryGetValue(key, out var v);
                value = v ?? string.Empty;
                return found;
            }
        }
    }
}
