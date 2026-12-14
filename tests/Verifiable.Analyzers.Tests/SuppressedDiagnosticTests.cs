using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #358. Another source generator can add an assembly-level suppression of <c>VER102</c> (or a pragma) to the build, and
/// <c>VerifiedBuildGenerator</c>, which cannot see generators' output, would still write a positive <c>CheckedBuild</c>
/// entry. <c>VER110</c> is reported by the analyzers, which see the whole compilation, as an error that no setting, pragma or suppressor can hide (an <c>[assembly: SuppressMessage]</c> that names <c>VER110</c> itself still can: Roslyn applies it to any diagnostic; that is deliberate and out of scope, docs/trusted-core.md), so the build fails and nothing is exported as checked.
/// </summary>
public class SuppressedDiagnosticTests
{
    private const string Library = """
        using Verifiable.Contracts;
        namespace L;
        [Verifiable] public static class Lib
        {
            public static int Get() { Spec.Ensures<int>(r => r == 6, "six"); return Seven(); }
            private static int Seven() => 7;
        }
        """;

    private const string Suppress = "[assembly: System.Diagnostics.CodeAnalysis.SuppressMessage(\"V\", \"VER102\")]\n";

    private const string SuppressVer107 = "[assembly: System.Diagnostics.CodeAnalysis.SuppressMessage(\"V\", \"VER107\")]\n";

    private static async Task<ImmutableArray<Diagnostic>> Run(
        string? generated = null,
        string source = Library,
        IReadOnlyDictionary<string, ReportDiagnostic>? specific = null,
        SyntaxTreeOptionsProvider? treeOptions = null,
        DiagnosticAnalyzer? extraAnalyzer = null,
        bool smt = false,
        (string Path, string Text)? extraSource = null)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Preview);
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable);
        if (specific is not null)
        {
            options = options.WithSpecificDiagnosticOptions(specific);
        }

        if (treeOptions is not null)
        {
            options = options.WithSyntaxTreeOptionsProvider(treeOptions);
        }

        var compilation = CSharpCompilation.Create(
            "SuppressedLib",
            extraSource is { } extra
                ? new[] { CSharpSyntaxTree.ParseText(source, parse, path: "Lib.cs"), CSharpSyntaxTree.ParseText(extra.Text, parse, path: extra.Path) }
                : new[] { CSharpSyntaxTree.ParseText(source, parse, path: "Lib.cs") },
            AnalyzerTestHarness.CollectDefaultReferences(extraReferences: null),
            options);
        var generators = AnalyzerTestHarness.CreateLibraryGenerators();
        if (generated is not null)
        {
            generators.Add(new AddsSource(generated).AsSourceGenerator());
        }

        CSharpGeneratorDriver.Create(generators, parseOptions: parse, optionsProvider: AnalyzerTestHarness.GeneratorOptions(AnalyzerTestHarness.CheckedBuild))
            .RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var generatorDiagnostics);

        var list = new List<DiagnosticAnalyzer> { new ProofSuppressionAuditor() };
        if (extraAnalyzer is not null)
        {
            list.Add(extraAnalyzer);
        }

        if (smt)
        {
            list.Add(new Smt.VerifiableSmtAnalyzer());
        }

        var analyzers = list.ToImmutableArray();
        var withAnalyzers = updated.WithAnalyzers(analyzers, new CompilationWithAnalyzersOptions(
            new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty), onAnalyzerException: null, concurrentAnalysis: false, logAnalyzerExecutionTime: false, reportSuppressedDiagnostics: true));
        var all = await withAnalyzers.GetAllDiagnosticsAsync(CancellationToken.None).ConfigureAwait(false);
        return all.AddRange(generatorDiagnostics);
    }

    private static Diagnostic Ver110(ImmutableArray<Diagnostic> diagnostics)
    {
        var found = Assert.Single(diagnostics, d => string.Equals(d.Id, "VER110", StringComparison.Ordinal));
        Assert.Equal(DiagnosticSeverity.Error, found.Severity);
        Assert.False(found.IsSuppressed);
        return found;
    }

    [Fact]
    public async Task Control_NoSuppression_ReportsNothing()
    {
        var diagnostics = await Run();
        Assert.DoesNotContain(diagnostics, d => string.Equals(d.Id, "VER110", StringComparison.Ordinal));
    }

    /// <summary>The Regex generator's files start with a bare pragma; it covers only its file, which holds no proved code.</summary>
    [Fact]
    public async Task GeneratorAddsBarePragmaFileWithNoVerifiableCode_IsNotReported()
    {
        var diagnostics = await Run(generated: "#pragma warning disable\nnamespace G { class C { } }\n");
        Assert.DoesNotContain(diagnostics, d => string.Equals(d.Id, "VER110", StringComparison.Ordinal));
    }

    private const string ShellWithBarePragma = "#pragma warning disable\nnamespace S { public static class Shell { public static int Call() => L.Lib.Get(); } }\n";

    /// <summary>VER008 and VER006 are reported in code that is not proved, so a bare pragma in a hand-written shell file hides them.</summary>
    [Fact]
    public async Task BarePragmaInHandWrittenFileWithNoProvedCode_IsReported() =>
        Ver110(await Run(extraSource: ("Shell.cs", "#pragma warning disable\nnamespace S { public static class Shell { public static int One() => 1; } }\n")));

    [Fact]
    public async Task BarePragmaInHandWrittenShellThatCallsProvedCode_IsReported() =>
        Ver110(await Run(extraSource: ("Shell.cs", ShellWithBarePragma)));

    /// <summary>Control: the same shell with no pragma says nothing.</summary>
    [Fact]
    public async Task ShellThatCallsProvedCode_WithNoPragma_IsNotReported()
    {
        var diagnostics = await Run(extraSource: ("Shell.cs", ShellWithBarePragma.Replace("#pragma warning disable\n", string.Empty, StringComparison.Ordinal)));
        Assert.DoesNotContain(diagnostics, d => string.Equals(d.Id, "VER110", StringComparison.Ordinal));
    }

    [Fact]
    public async Task BarePragmaInGeneratedFileThatCallsProvedCode_IsReported() =>
        Ver110(await Run(generated: ShellWithBarePragma));

    [Fact]
    public async Task BarePragmaInGeneratedFileWithAnAutoGeneratedHeaderThatCallsProvedCode_IsReported() =>
        Ver110(await Run(extraSource: ("Shell.cs", "// <auto-generated />\n" + ShellWithBarePragma)));

    [Fact]
    public async Task GeneratorAddsAssemblySuppressMessage_IsReported() =>
        Assert.Contains("VER102", Ver110(await Run(generated: Suppress)).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    [Fact]
    public async Task GeneratorAddsAssemblySuppressMessage_AlsoSuppressingVer107_IsStillReported() =>
        Ver110(await Run(generated: Suppress + SuppressVer107));

    [Fact]
    public async Task GeneratorAddsPragma_IsReported() =>
        Ver110(await Run(generated: "#pragma warning disable VER102\nnamespace G { class C { } }\n"));

    [Fact]
    public async Task GeneratorAddsPragmaOnVer102AndVer110_IsStillReported() =>
        Ver110(await Run(generated: "#pragma warning disable VER102\n#pragma warning disable VER110\nnamespace G { class C { } }\n"));

    [Fact]
    public async Task SourceSuppressMessageOnType_IsReported()
    {
        var source = Library.Replace("[Verifiable] public static class Lib", """[Verifiable, System.Diagnostics.CodeAnalysis.SuppressMessage("V", "VER102")] public static class Lib""", StringComparison.Ordinal);
        Ver110(await Run(source: source));
    }

    [Fact]
    public async Task SourcePragma_IsReported() =>
        Ver110(await Run(source: "#pragma warning disable VER102\n" + Library));

    [Theory]
    [InlineData(ReportDiagnostic.Suppress)]
    [InlineData(ReportDiagnostic.Warn)]
    [InlineData(ReportDiagnostic.Info)]
    public async Task NoWarnOrLoweredSeverity_IsReported_AndCannotLowerVer110(ReportDiagnostic level)
    {
        var specific = new Dictionary<string, ReportDiagnostic>(StringComparer.Ordinal) { ["VER102"] = level, ["VER110"] = level };
        Ver110(await Run(specific: specific));
    }

    [Fact]
    public async Task EditorconfigSeverity_IsReported_AndCannotLowerVer110() =>
        Ver110(await Run(treeOptions: new FixedTreeOptions(ReportDiagnostic.Suppress)));

    [Fact]
    public async Task DiagnosticSuppressor_CannotHideVer110() =>
        Ver110(await Run(generated: Suppress, extraAnalyzer: HideVerSuppressor()));

    /// <summary>Roslyn does not let a suppressor hide an error: the unproved <c>VER102</c> stays, with or without one.</summary>
    [Fact]
    public async Task DiagnosticSuppressor_CannotHideVer102Error()
    {
        var diagnostics = await Run(extraAnalyzer: HideVerSuppressor(), smt: true);
        var ver102 = Assert.Single(diagnostics, d => string.Equals(d.Id, "VER102", StringComparison.Ordinal));
        Assert.False(ver102.IsSuppressed);
    }

    [Fact]
    public async Task SuppressedBuild_StillWritesNoUsableEntry_BecauseTheBuildFails()
    {
        // The generator cannot see the generated suppression, so it writes the positive entry; the analyzer error is what stops the build.
        var diagnostics = await Run(generated: Suppress);
        Assert.Equal(DiagnosticSeverity.Error, Ver110(diagnostics).Severity);
    }

    private sealed class AddsSource : IIncrementalGenerator
    {
        private readonly string text;

        public AddsSource(string text) => this.text = text;

        public void Initialize(IncrementalGeneratorInitializationContext context) =>
            context.RegisterPostInitializationOutput(c => c.AddSource("Other.g.cs", SourceText.From(text, System.Text.Encoding.UTF8)));
    }

    private sealed class FixedTreeOptions : SyntaxTreeOptionsProvider
    {
        private readonly ReportDiagnostic level;

        public FixedTreeOptions(ReportDiagnostic level) => this.level = level;

        public override GeneratedKind IsGenerated(SyntaxTree tree, CancellationToken cancellationToken) => GeneratedKind.Unknown;

        public override bool TryGetDiagnosticValue(SyntaxTree tree, string diagnosticId, CancellationToken cancellationToken, out ReportDiagnostic severity)
        {
            severity = level;
            return diagnosticId.StartsWith("VER", StringComparison.Ordinal);
        }

        public override bool TryGetGlobalDiagnosticValue(string diagnosticId, CancellationToken cancellationToken, out ReportDiagnostic severity)
        {
            severity = level;
            return diagnosticId.StartsWith("VER", StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A <c>DiagnosticSuppressor</c> that hides <c>VER102</c> and <c>VER110</c>, compiled and loaded at run time: the compiler
    /// loads a suppressor from an analyzer assembly, and the analyzer-project rules do not apply to this test project.
    /// </summary>
    private static readonly Lazy<Type> HideVerType = new(LoadHideVer);

    private static DiagnosticAnalyzer HideVerSuppressor() => (DiagnosticAnalyzer)Activator.CreateInstance(HideVerType.Value)!;

    private static Type LoadHideVer()
    {
        const string code = """
            using System.Collections.Immutable;
            using Microsoft.CodeAnalysis;
            using Microsoft.CodeAnalysis.Diagnostics;
            [DiagnosticAnalyzer(LanguageNames.CSharp)]
            public sealed class HideVer : DiagnosticSuppressor
            {
                private static readonly SuppressionDescriptor Hide110 = new("HIDE110", "VER110", "test");
                private static readonly SuppressionDescriptor Hide102 = new("HIDE102", "VER102", "test");
                public override ImmutableArray<SuppressionDescriptor> SupportedSuppressions { get; } = ImmutableArray.Create(Hide110, Hide102);
                public override void ReportSuppressions(SuppressionAnalysisContext context)
                {
                    foreach (var d in context.ReportedDiagnostics)
                    {
                        context.ReportSuppression(Suppression.Create(d.Id == "VER110" ? Hide110 : Hide102, d));
                    }
                }
            }
            """;
        var compilation = CSharpCompilation.Create(
            "HideVerSuppressor",
            [CSharpSyntaxTree.ParseText(code)],
            AnalyzerTestHarness.CollectDefaultReferences(extraReferences: null),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new System.IO.MemoryStream();
        var emitted = compilation.Emit(stream);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));
        stream.Position = 0;
        var assembly = System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromStream(stream);
        return assembly.GetType("HideVer")!;
    }
}
