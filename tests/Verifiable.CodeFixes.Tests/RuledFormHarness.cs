using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Verifiable.Analyzers;
using Verifiable.Analyzers.Smt;
using Verifiable.Contracts;
using Verifiable.Generators;
using Xunit;

namespace Verifiable.CodeFixes.Tests;

/// <summary>
/// Projects in memory, each referencing the ones before it: builds them with the generators, applies the VER010 fix, and
/// runs the result.
/// </summary>
internal static class RuledFormHarness
{
    internal sealed record Source(string Project, string Path, string Text);

    private static readonly CSharpParseOptions Parse = new(LanguageVersion.Preview);

    private static readonly IReadOnlyList<MetadataReference> References =
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Append(typeof(VerifiableAttribute).Assembly.Location)
            .Append(typeof(ImmutableList).Assembly.Location)
            .Distinct(StringComparer.Ordinal)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToList();

    private static CSharpCompilationOptions Options =>
        new(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable);

    /// <summary>The properties of a checked build, so a consumer believes what a library records of its checks.</summary>
    private static readonly AnalyzerConfigOptionsProvider CheckedBuild = new Properties(
        ((string[])typeof(VerifiedBuildGenerator).GetField("RequiredProperties", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(obj: null)!)
            .ToDictionary(p => "build_property." + p, _ => "", StringComparer.Ordinal));

    private sealed class Properties(Dictionary<string, string> values) : AnalyzerConfigOptionsProvider
    {
        private readonly Values _values = new(values);

        public override AnalyzerConfigOptions GlobalOptions => _values;

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => _values;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => _values;

        private sealed class Values(Dictionary<string, string> values) : AnalyzerConfigOptions
        {
            public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) => values.TryGetValue(key, out value);
        }
    }

    private static List<SyntaxTree> Generate(CSharpCompilation compilation)
    {
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new TypeAliasGenerator().AsSourceGenerator(), new MapToGenerator().AsSourceGenerator(), new EntryGuardGenerator().AsSourceGenerator(), new ContractMetadataGenerator().AsSourceGenerator(), new VerifiedBuildGenerator().AsSourceGenerator()],
            parseOptions: Parse, optionsProvider: CheckedBuild);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out _);
        return updated.SyntaxTrees.Except(compilation.SyntaxTrees).ToList();
    }

    /// <summary>The SDK's JSON source generator, for the projects that declare a context.</summary>
    private static readonly AnalyzerFileReference JsonGenerator = new(
        Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "..", "..", "..",
            "packs", "Microsoft.NETCore.App.Ref", Environment.Version.ToString(), "analyzers", "dotnet", "cs", "System.Text.Json.SourceGeneration.dll"),
        new Loader());

    private sealed class Loader : IAnalyzerAssemblyLoader
    {
        public void AddDependencyLocation(string fullPath)
        {
        }

        public Assembly LoadFromPath(string fullPath) => Assembly.LoadFrom(fullPath);
    }

    private static bool UsesJsonGenerator(IEnumerable<Source> sources) =>
        sources.Any(s => s.Text.Contains("JsonSerializerContext", StringComparison.Ordinal));

    private static List<(string Name, CSharpCompilation Compilation, List<SyntaxTree> Generated)> Compile(IReadOnlyList<Source> sources)
    {
        var built = new List<(string Name, CSharpCompilation Compilation, List<SyntaxTree> Generated)>();
        foreach (var project in sources.Select(s => s.Project).Distinct(StringComparer.Ordinal))
        {
            var compilation = CSharpCompilation.Create(
                project,
                sources.Where(s => string.Equals(s.Project, project, StringComparison.Ordinal)).Select(s => CSharpSyntaxTree.ParseText(s.Text, Parse, path: s.Path)),
                References.Concat(built.Select(b => (MetadataReference)b.Compilation.ToMetadataReference())),
                Options);
            var generated = Generate(compilation);
            var full = compilation.AddSyntaxTrees(generated);
            if (UsesJsonGenerator(sources.Where(s => string.Equals(s.Project, project, StringComparison.Ordinal))))
            {
                // Kept out of the documents: the workspace runs this generator itself, on the text as it is.
                GeneratorDriver json = CSharpGeneratorDriver.Create(JsonGenerator.GetGenerators(LanguageNames.CSharp), parseOptions: Parse);
                json.RunGeneratorsAndUpdateCompilation(full, out var updated, out _);
                full = (CSharpCompilation)updated;
            }

            built.Add((project, full, generated));
        }

        return built;
    }

    /// <summary>The errors of the compiler and of the analyzers that decide a build.</summary>
    internal static async Task<List<string>> ErrorsAsync(IReadOnlyList<Source> sources)
    {
        var errors = new List<string>();
        foreach (var (_, compilation, _) in Compile(sources))
        {
            var analyzed = await compilation
                .WithAnalyzers([new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer(), new EntryGuardAnalyzer()], new AnalyzerOptions([], CheckedBuild))
                .GetAnalyzerDiagnosticsAsync().ConfigureAwait(false);
            errors.AddRange(compilation.GetDiagnostics().Concat(analyzed)
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => d.Id + " " + d.Location.GetLineSpan() + " " + d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)));
        }

        return errors;
    }

    /// <summary>What <c>Probe.Run()</c> of the last project that declares it answers.</summary>
    internal static string Run(IReadOnlyList<Source> sources)
    {
        var context = new AssemblyLoadContext("probe", isCollectible: true);
        var loaded = new Dictionary<string, Assembly>(StringComparer.Ordinal);
        context.Resolving += (_, name) => loaded.TryGetValue(name.Name!, out var found) ? found : null;
        foreach (var (name, compilation, _) in Compile(sources))
        {
            using var image = new MemoryStream();
            var emitted = compilation.Emit(image);
            Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
            image.Position = 0;
            loaded[name] = context.LoadFromStream(image);
        }

        var probe = loaded.Values.Select(a => a.GetType("Probe")).Last(t => t is not null)!;
        return (string)probe.GetMethod("Run")!.Invoke(obj: null, parameters: null)!;
    }

    /// <summary>What VER010 says of the types of the last project.</summary>
    internal static async Task<string> MessagesAsync(IReadOnlyList<Source> sources)
    {
        var compilation = Compile(sources)[^1].Compilation;
        var reported = await compilation.WithAnalyzers([new RuledFormAnalyzer()]).GetAnalyzerDiagnosticsAsync().ConfigureAwait(false);
        return string.Join('\n', reported.Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)));
    }

    /// <summary>The reports of VER010, and the sources after its first fix, or null when none is offered.</summary>
    internal static async Task<(int Reports, List<Source>? Fixed)> FixAsync(IReadOnlyList<Source> sources)
    {
        using var workspace = new AdhocWorkspace();
        var solution = workspace.CurrentSolution;
        var documents = new Dictionary<DocumentId, Source>();
        var projects = new List<ProjectId>();
        foreach (var (name, _, generated) in Compile(sources))
        {
            var id = ProjectId.CreateNewId(name);
            solution = solution.AddProject(ProjectInfo.Create(id, VersionStamp.Create(), name, name, LanguageNames.CSharp,
                compilationOptions: Options, parseOptions: Parse, metadataReferences: References,
                projectReferences: projects.Select(p => new ProjectReference(p))));
            projects.Add(id);
            if (UsesJsonGenerator(sources.Where(s => string.Equals(s.Project, name, StringComparison.Ordinal))))
            {
                solution = solution.AddAnalyzerReference(id, JsonGenerator);
            }

            foreach (var source in sources.Where(s => string.Equals(s.Project, name, StringComparison.Ordinal)))
            {
                var document = DocumentId.CreateNewId(id);
                solution = solution.AddDocument(document, source.Path, SourceText.From(source.Text), filePath: source.Path);
                documents[document] = source;
            }

            foreach (var tree in generated)
            {
                solution = solution.AddDocument(DocumentId.CreateNewId(id), Path.GetFileName(tree.FilePath), await tree.GetTextAsync().ConfigureAwait(false), filePath: tree.FilePath);
            }
        }

        var reports = 0;
        var provider = new RuledFormCodeFixProvider();
        foreach (var project in projects)
        {
            var compilation = (await solution.GetProject(project)!.GetCompilationAsync().ConfigureAwait(false))!;
            foreach (var diagnostic in await compilation.WithAnalyzers([new RuledFormAnalyzer()]).GetAnalyzerDiagnosticsAsync().ConfigureAwait(false))
            {
                reports++;
                Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
                var actions = new List<CodeAction>();
                await provider.RegisterCodeFixesAsync(new CodeFixContext(
                    solution.GetDocument(diagnostic.Location.SourceTree)!, diagnostic, (a, _) => actions.Add(a), CancellationToken.None)).ConfigureAwait(false);
                if (actions.Count == 0)
                {
                    continue;
                }

                var changed = (await actions[0].GetOperationsAsync(CancellationToken.None).ConfigureAwait(false)).OfType<ApplyChangesOperation>().Single().ChangedSolution;
                var result = new Dictionary<Source, string>();
                foreach (var pair in documents)
                {
                    result[pair.Value] = (await changed.GetDocument(pair.Key)!.GetTextAsync().ConfigureAwait(false)).ToString();
                }

                return (reports, sources.Select(s => s with { Text = result[s] }).ToList());
            }
        }

        return (reports, null);
    }
}
