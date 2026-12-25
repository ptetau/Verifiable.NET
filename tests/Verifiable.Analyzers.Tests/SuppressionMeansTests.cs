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
        var category = ProofSuppressionAuditor.AllDescriptors.First(d => string.Equals(d.Id, id, StringComparison.Ordinal)).Category.ToLowerInvariant();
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
    [InlineData("[assembly: System.Diagnostics.CodeAnalysis.SuppressMessage(\"V\", \"VER108\")]\n", ReportDiagnostic.Default)]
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

    /// <summary>
    /// <c>NotConfigurable</c> alone is not enough: a <c>[SuppressMessage]</c> then hides the text of an error that still stops
    /// the compiler, so the build fails, or a rebuild passes on a stale assembly, and says nothing.
    /// </summary>
    [Fact]
    public void EveryDescriptorOfARuleThatGuardsTheAudit_CanBeNeitherConfiguredNorSuppressed()
    {
        var open = typeof(VerifiableDescriptors).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Select(f => (f.Name, Descriptor: (DiagnosticDescriptor)f.GetValue(obj: null)!))
            .Where(d => d.Descriptor.Id is "VER108" or "VER110" &&
                (!d.Descriptor.CustomTags.Contains(WellKnownDiagnosticTags.NotConfigurable, StringComparer.Ordinal) ||
                    !d.Descriptor.CustomTags.Contains(WellKnownDiagnosticTags.Compiler, StringComparer.Ordinal)))
            .Select(d => d.Name);
        Assert.Empty(open);
    }

    private const string Hide = "[System.Diagnostics.CodeAnalysis.SuppressMessage(\"V\", \"VER408\")]";

    /// <summary>One program per place that can hold an attribute, with <c>{A}</c> there.</summary>
    private static readonly Dictionary<string, (string Kind, string Program)> Places = new(StringComparer.Ordinal)
    {
        ["assembly"] = ("CompilationUnit", "[assembly: System.Diagnostics.CodeAnalysis.SuppressMessage(\"V\", \"VER408\")]"),
        ["class"] = ("ClassDeclaration", "{A} class C { }"),
        ["struct"] = ("StructDeclaration", "{A} struct C { }"),
        ["record"] = ("RecordDeclaration", "{A} record C;"),
        ["interface"] = ("InterfaceDeclaration", "{A} interface C { }"),
        ["enum"] = ("EnumDeclaration", "{A} enum C { One }"),
        ["enum member"] = ("EnumMemberDeclaration", "enum C { {A} One }"),
        ["delegate"] = ("DelegateDeclaration", "{A} delegate void D();"),
        ["method"] = ("MethodDeclaration", "class C { {A} void M() { } }"),
        ["operator"] = ("OperatorDeclaration", "class C { {A} public static C operator +(C a) => a; }"),
        ["conversion"] = ("ConversionOperatorDeclaration", "class C { {A} public static implicit operator int(C a) => 0; }"),
        ["constructor"] = ("ConstructorDeclaration", "class C { {A} C() { } }"),
        ["finalizer"] = ("DestructorDeclaration", "class C { {A} ~C() { } }"),
        ["property"] = ("PropertyDeclaration", "class C { {A} int P => 1; }"),
        ["indexer"] = ("IndexerDeclaration", "class C { {A} int this[int i] => i; }"),
        ["event"] = ("EventDeclaration", "class C { {A} event System.Action E { add { } remove { } } }"),
        ["field event"] = ("EventFieldDeclaration", "class C { {A} event System.Action? E; void M() => E?.Invoke(); }"),
        ["field"] = ("FieldDeclaration", "class C { {A} public int F; }"),
        ["accessor"] = ("AccessorDeclaration", "class C { int P { {A} get => 1; } }"),
        ["parameter"] = ("Parameter", "class C { void M({A} int x) { } }"),
        ["type parameter"] = ("TypeParameter", "class C<{A} T> { }"),
        ["local function"] = ("LocalFunctionStatement", "class C { int M() { {A} static int F() => 1; return F(); } }"),
        ["top-level local function"] = ("LocalFunctionStatement", "{A} static int F() => 1; F();"),
        ["lambda"] = ("ParenthesizedLambdaExpression", "class C { System.Func<int> M() => {A} () => 1; }"),
        ["lambda parameter"] = ("Parameter", "class C { System.Func<int, int> M() => ({A} int x) => x; }"),
        ["return target"] = ("MethodDeclaration", "class C { [return: System.Diagnostics.CodeAnalysis.SuppressMessage(\"V\", \"VER408\")] int M() => 1; }"),
        ["field target"] = ("PropertyDeclaration", "class C { [field: System.Diagnostics.CodeAnalysis.SuppressMessage(\"V\", \"VER408\")] int P { get; set; } }"),
    };

    /// <summary>The syntax that has a list for attributes, where C# allows none.</summary>
    private static readonly string[] NoAttributes =
    [
        "Block", "BreakStatement", "CheckedStatement", "ContinueStatement", "DoStatement", "EmptyStatement", "ExpressionStatement",
        "FileScopedNamespaceDeclaration", "FixedStatement", "ForEachStatement", "ForEachVariableStatement", "ForStatement",
        "GlobalStatement", "GotoStatement", "IfStatement", "IncompleteMember", "LabeledStatement", "LocalDeclarationStatement",
        "LockStatement", "NamespaceDeclaration", "ReturnStatement", "SwitchStatement", "ThrowStatement", "TryStatement",
        "UnsafeStatement", "UsingStatement", "WhileStatement", "YieldStatement", "SimpleLambdaExpression", "ExtensionDeclaration", "FunctionPointerParameter",
    ];

    [Fact]
    public void EverySyntaxThatCanHoldAnAttribute_HasAPlace()
    {
        var kinds = typeof(Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax).Assembly.GetExportedTypes()
            .Where(t => !t.IsAbstract && typeof(CSharpSyntaxNode).IsAssignableFrom(t) && t.GetProperty("AttributeLists") is not null)
            .Select(t => t.Name.Replace("Syntax", string.Empty, StringComparison.Ordinal));
        Assert.Empty(kinds.Except(Places.Values.Select(p => p.Kind).Concat(NoAttributes), StringComparer.Ordinal));
    }

    public static TheoryData<string> PlaceNames => [.. Places.Keys];

    [Theory]
    [MemberData(nameof(PlaceNames))]
    public async Task NoPlaceHidesARule(string place)
    {
        var (kind, program) = Places[place];
        var source = program.Replace("{A}", Hide, StringComparison.Ordinal);
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview));
        var root = await tree.GetRootAsync();
        Assert.Contains(root.DescendantNodesAndSelf(), n => string.Equals(n.GetType().Name, kind + "Syntax", StringComparison.Ordinal));

        var diagnostics = await Analyze(new Build(source));
        Assert.DoesNotContain(diagnostics, d => d.Id.StartsWith("CS", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error && d.Id is not ("CS5001" or "CS8805"));
        Assert.True(Fails(diagnostics), string.Join('\n', diagnostics));
    }

    /// <summary>
    /// A bare pragma in a file that only looks generated is project source, which a generator sees and real generator output it
    /// does not: it counts when the file uses the contracts library.
    /// </summary>
    [Theory]
    [InlineData("namespace S { static class Todo { static int Value() => Verifiable.Contracts.Spec.Hole<int>(\"C1\"); } }", true)]
    [InlineData("using Verifiable.Contracts; namespace S { [Unverifiable] static class Todo { } }", true)]
    [InlineData("namespace Data.Migrations { partial class Initial { protected virtual void Up() { object? x = null; } } }", false)]
    public void ABarePragmaInALookingGeneratedSourceFile(string code, bool fails)
    {
        var compilation = CSharpCompilation.Create(
            "Generated",
            [CSharpSyntaxTree.ParseText("// <auto-generated/>\n#pragma warning disable\n" + code, path: "Initial.Designer.cs")],
            AnalyzerTestHarness.CollectDefaultReferences(extraReferences: null),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        CSharpGeneratorDriver.Create(AnalyzerTestHarness.CreateLibraryGenerators(), optionsProvider: AnalyzerTestHarness.GeneratorOptions())
            .RunGeneratorsAndUpdateCompilation(compilation, out _, out var reported);
        Assert.Equal(fails, reported.Any(d => string.Equals(d.Id, "VER110", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error));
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
