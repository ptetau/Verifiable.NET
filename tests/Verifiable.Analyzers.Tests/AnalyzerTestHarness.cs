using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Contracts;
using Verifiable.Generators;

namespace Verifiable.Analyzers.Tests;

internal static class AnalyzerTestHarness
{
    public static Task<ImmutableArray<Diagnostic>> AnalyzeAsync(
        string source,
        params DiagnosticAnalyzer[] analyzers) =>
        AnalyzeWithOptionsAsync(source, null, analyzers);

    public static Task<ImmutableArray<Diagnostic>> AnalyzeWithOptionsAsync(
        string source,
        IReadOnlyDictionary<string, string>? buildProperties,
        params DiagnosticAnalyzer[] analyzers) =>
        AnalyzeWithOptionsAndGeneratorsAsync(source, buildProperties, null, analyzers);

    public static Task<ImmutableArray<Diagnostic>> AnalyzeWithOptionsAndGeneratorsAsync(
        string source,
        IReadOnlyDictionary<string, string>? buildProperties,
        IEnumerable<ISourceGenerator>? extraGenerators,
        params DiagnosticAnalyzer[] analyzers) =>
        AnalyzeWithReferencesAsync(source, null, buildProperties, extraGenerators, analyzers);

    public static MetadataReference CompileLibraryReference(
        string source,
        string assemblyName = "ReferencedLibrary",
        IEnumerable<MetadataReference>? extraReferences = null) =>
        Emit(LibraryCompilation(source, assemblyName, buildProperties: null, generators: null, extraReferences), assemblyName);

    /// <summary>
    /// As <see cref="CompileLibraryReference(string, string, IEnumerable{MetadataReference}?)"/>, with
    /// <paramref name="buildProperties"/> (in place of <see cref="CheckedBuild"/>) given to the generators and,
    /// when <paramref name="generators"/> is set, only those.
    /// </summary>
    public static MetadataReference CompileLibraryReference(
        string source,
        string assemblyName,
        IReadOnlyDictionary<string, string>? buildProperties,
        IEnumerable<ISourceGenerator>? generators,
        Func<CSharpCompilationOptions, CSharpCompilationOptions>? configure = null,
        IEnumerable<MetadataReference>? extraReferences = null,
        IEnumerable<SyntaxTree>? extraTrees = null) =>
        Emit(LibraryCompilation(source, assemblyName, buildProperties, generators, extraReferences, configure, extraTrees), assemblyName);

    /// <summary>
    /// What the build of a library tells its generators by default: nothing that weakens a check, so
    /// <c>VerifiedBuildGenerator</c> writes its <c>CheckedBuild</c> entry and other assemblies believe its <c>Checked</c>
    /// entries (#250). Every property that generator decides from is visible, unset, as <c>Verifiable.NET.props</c> makes
    /// it; a build that hides one is not a checked build.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> CheckedBuild =
        VerifiedBuildGenerator.RequiredProperties.ToDictionary(p => "build_property." + p, _ => "", StringComparer.Ordinal);

    /// <summary>The build properties a generator driver gives the generators; <see cref="CheckedBuild"/> by default.</summary>
    public static AnalyzerConfigOptionsProvider GeneratorOptions(IReadOnlyDictionary<string, string>? buildProperties = null) =>
        new DictionaryConfigOptionsProvider(buildProperties ?? CheckedBuild);

    /// <summary>
    /// The library as a source reference (a <see cref="CompilationReference"/>, as the IDE references another project),
    /// after the default generators ran on it, with <paramref name="buildProperties"/> given to them.
    /// </summary>
    public static MetadataReference CompileLibrarySourceReference(
        string source,
        string assemblyName = "ReferencedLibrary",
        IReadOnlyDictionary<string, string>? buildProperties = null,
        IEnumerable<ISourceGenerator>? generators = null,
        Func<CSharpCompilationOptions, CSharpCompilationOptions>? configure = null,
        IEnumerable<SyntaxTree>? extraTrees = null) =>
        LibraryCompilation(source, assemblyName, buildProperties, generators, extraReferences: null, configure, extraTrees).ToMetadataReference();

    private static PortableExecutableReference Emit(Compilation compilation, string assemblyName)
    {
        using var ms = new System.IO.MemoryStream();
        var emitResult = compilation.Emit(ms);
        if (!emitResult.Success)
        {
            throw new InvalidOperationException($"Failed to emit library {assemblyName}: " +
                string.Join(Environment.NewLine, emitResult.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        }

        return MetadataReference.CreateFromImage(ms.ToArray());
    }

    internal static Compilation LibraryCompilation(
        string source,
        string assemblyName,
        IReadOnlyDictionary<string, string>? buildProperties,
        IEnumerable<ISourceGenerator>? generators,
        IEnumerable<MetadataReference>? extraReferences,
        Func<CSharpCompilationOptions, CSharpCompilationOptions>? configure = null,
        IEnumerable<SyntaxTree>? extraTrees = null)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var syntaxTree = CSharpSyntaxTree.ParseText(source, parseOptions, path: $"{assemblyName}.cs");
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable);
        var compilation = CSharpCompilation.Create(
            assemblyName,
            [syntaxTree, .. extraTrees ?? []],
            CollectDefaultReferences(extraReferences),
            configure is null ? options : configure(options));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators ?? CreateLibraryGenerators(),
            parseOptions: parseOptions,
            optionsProvider: new DictionaryConfigOptionsProvider(buildProperties ?? CheckedBuild));
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var genDiagnostics);
        // VER108 is VerifiedBuildGenerator's report of a file posing as a generator's (#250): a library built here is the
        // build that let it through (VER108 suppressed), so that its callers see what such a build writes.
        var genErrors = genDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "VER108", StringComparison.Ordinal)).ToList();
        if (genErrors.Count > 0)
        {
            throw new InvalidOperationException($"Library generator errors in {assemblyName}: " +
                string.Join(Environment.NewLine, genErrors.Select(d => d.ToString())));
        }

        return updated;
    }

    public static Task<ImmutableArray<Diagnostic>> AnalyzeWithReferencesAsync(
        string source,
        IEnumerable<MetadataReference>? extraReferences,
        IReadOnlyDictionary<string, string>? buildProperties,
        IEnumerable<ISourceGenerator>? extraGenerators,
        params DiagnosticAnalyzer[] analyzers) =>
        AnalyzeWithLanguageVersionAsync(source, LanguageVersion.Preview, extraReferences, buildProperties, extraGenerators, analyzers);

    /// <summary>As <see cref="AnalyzeWithReferencesAsync"/>, for code written in an older C# (C# 12 binds <c>f(a, b)</c> to a <c>params T[]</c> overload).</summary>
    public static Task<ImmutableArray<Diagnostic>> AnalyzeWithLanguageVersionAsync(
        string source,
        LanguageVersion languageVersion,
        IEnumerable<MetadataReference>? extraReferences,
        IReadOnlyDictionary<string, string>? buildProperties,
        IEnumerable<ISourceGenerator>? extraGenerators,
        params DiagnosticAnalyzer[] analyzers) =>
        AnalyzeCoreAsync(source, languageVersion, Platform.AnyCpu, extraReferences, buildProperties, extraGenerators, analyzers);

    /// <summary>As <see cref="AnalyzeWithOptionsAsync"/>, for an assembly built for one platform (<c>PlatformTarget</c>): it pins the width of <c>nint</c> (#194).</summary>
    public static Task<ImmutableArray<Diagnostic>> AnalyzeOnPlatformAsync(
        string source,
        Platform platform,
        IReadOnlyDictionary<string, string>? buildProperties,
        params DiagnosticAnalyzer[] analyzers) =>
        AnalyzeCoreAsync(source, LanguageVersion.Preview, platform, null, buildProperties, null, analyzers);

    /// <summary>
    /// The default references, collected once. A suite that compiles thousands of programs (the cross-assembly translation validation, #229)
    /// uses it instead of <see cref="CollectDefaultReferences"/>, which reads every loaded assembly again on each call; that churn pushed the
    /// Linux test host past the runner's memory. Only for programs that need nothing beyond the BCL and Verifiable.Contracts.
    /// </summary>
    internal static readonly Lazy<ImmutableArray<MetadataReference>> DefaultReferenceSnapshot = new(() => [.. CollectDefaultReferences(null)]);

    /// <summary>As <see cref="AnalyzeWithReferencesAsync"/>, over <see cref="DefaultReferenceSnapshot"/> plus <paramref name="extraReferences"/>.</summary>
    public static Task<ImmutableArray<Diagnostic>> AnalyzeWithSnapshotReferencesAsync(
        string source,
        IEnumerable<MetadataReference> extraReferences,
        IReadOnlyDictionary<string, string>? buildProperties,
        params DiagnosticAnalyzer[] analyzers) =>
        AnalyzeCompilationAsync(
            source, LanguageVersion.Preview, Platform.AnyCpu, [.. DefaultReferenceSnapshot.Value, .. extraReferences], buildProperties, null, analyzers);

    private static Task<ImmutableArray<Diagnostic>> AnalyzeCoreAsync(
        string source,
        LanguageVersion languageVersion,
        Platform platform,
        IEnumerable<MetadataReference>? extraReferences,
        IReadOnlyDictionary<string, string>? buildProperties,
        IEnumerable<ISourceGenerator>? extraGenerators,
        DiagnosticAnalyzer[] analyzers) =>
        AnalyzeCompilationAsync(source, languageVersion, platform, CollectDefaultReferences(extraReferences), buildProperties, extraGenerators, analyzers);

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeCompilationAsync(
        string source,
        LanguageVersion languageVersion,
        Platform platform,
        IEnumerable<MetadataReference> refs,
        IReadOnlyDictionary<string, string>? buildProperties,
        IEnumerable<ISourceGenerator>? extraGenerators,
        DiagnosticAnalyzer[] analyzers)
    {
        var parseOptions = new CSharpParseOptions(languageVersion);
        var syntaxTree = CSharpSyntaxTree.ParseText(source, parseOptions, path: "TestInput.cs");

        var compilation = CSharpCompilation.Create(
            "AnalyzerTestAssembly",
            [syntaxTree],
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable, platform: platform));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: CreateDefaultGenerators(extraGenerators),
            parseOptions: parseOptions);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updatedCompilation, out var genDiagnostics);

        AnalyzerOptions? analyzerOptions = new AnalyzerOptions(
            ImmutableArray<AdditionalText>.Empty,
            new DictionaryConfigOptionsProvider(buildProperties ?? new Dictionary<string, string>()));

        var withAnalyzers = updatedCompilation.WithAnalyzers(
            ImmutableArray.Create(analyzers),
            analyzerOptions);

        var analyzerDiagnostics = await withAnalyzers.LocatedDiagnosticsAsync();
        return genDiagnostics.IsDefaultOrEmpty
            ? analyzerDiagnostics
            : analyzerDiagnostics.AddRange(genDiagnostics);
    }

    /// <summary>Analyzes one source file with <c>AdditionalFiles</c> items such as <c>verifiable.clauses.json</c>.</summary>
    public static Task<ImmutableArray<Diagnostic>> AnalyzeWithAdditionalFilesAsync(
        string source,
        IEnumerable<(string Path, string Text)> additionalFiles,
        params DiagnosticAnalyzer[] analyzers) =>
        AnalyzeWithAdditionalFilesAsync(source, additionalFiles, null, analyzers);

    public static async Task<ImmutableArray<Diagnostic>> AnalyzeWithAdditionalFilesAsync(
        string source,
        IEnumerable<(string Path, string Text)> additionalFiles,
        IReadOnlyDictionary<string, string>? buildProperties,
        params DiagnosticAnalyzer[] analyzers)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var syntaxTree = CSharpSyntaxTree.ParseText(source, parseOptions, path: "TestInput.cs");
        var compilation = CSharpCompilation.Create(
            "AnalyzerTestAssembly",
            [syntaxTree],
            CollectDefaultReferences(null),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: CreateDefaultGenerators(null),
            parseOptions: parseOptions);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updatedCompilation, out _);

        var texts = additionalFiles
            .Select(f => (AdditionalText)new InMemoryAdditionalText(f.Path, f.Text))
            .ToImmutableArray();
        var options = new AnalyzerOptions(texts, new DictionaryConfigOptionsProvider(buildProperties ?? new Dictionary<string, string>()));
        var withAnalyzers = updatedCompilation.WithAnalyzers(ImmutableArray.Create(analyzers), options);
        return await withAnalyzers.LocatedDiagnosticsAsync();
    }

    private sealed class InMemoryAdditionalText(string path, string text) : AdditionalText
    {
        public override string Path { get; } = path;
        public override Microsoft.CodeAnalysis.Text.SourceText GetText(System.Threading.CancellationToken cancellationToken = default) =>
            Microsoft.CodeAnalysis.Text.SourceText.From(text);
    }

    /// <summary>
    /// Like <see cref="AnalyzeAsync"/> (generators run), but suppressed diagnostics are reported too (check
    /// <see cref="Diagnostic.IsSuppressed"/>), with an optional fixed list of reference assemblies.
    /// </summary>
    public static async Task<ImmutableArray<Diagnostic>> AnalyzeReportingSuppressedAsync(
        string source,
        DiagnosticAnalyzer[] analyzers,
        System.Threading.CancellationToken cancellationToken,
        IEnumerable<string>? referencePaths = null,
        IEnumerable<MetadataReference>? extraReferences = null,
        IEnumerable<string>? symbols = null)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview, preprocessorSymbols: symbols);
        var syntaxTree = CSharpSyntaxTree.ParseText(source, parseOptions, path: "TestInput.cs");
        var compilation = CSharpCompilation.Create(
            "AnalyzerTestAssembly",
            [syntaxTree],
            referencePaths is null
                ? CollectDefaultReferences(extraReferences)
                : [.. referencePaths.Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)), .. extraReferences ?? []],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: CreateDefaultGenerators(null),
            parseOptions: parseOptions);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updatedCompilation, out var genDiagnostics);

        var options = new CompilationWithAnalyzersOptions(
            options: new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty, new DictionaryConfigOptionsProvider(new Dictionary<string, string>())),
            onAnalyzerException: null,
            concurrentAnalysis: false,
            logAnalyzerExecutionTime: false,
            reportSuppressedDiagnostics: true);

        var withAnalyzers = updatedCompilation.WithAnalyzers(ImmutableArray.Create(analyzers), options);
        var analyzerDiagnostics = await withAnalyzers.LocatedDiagnosticsAsync(keepOpenTypes: true, cancellationToken);
        return genDiagnostics.IsDefaultOrEmpty ? analyzerDiagnostics : analyzerDiagnostics.AddRange(genDiagnostics);
    }

    /// <summary>
    /// Compiles several source files into one assembly and returns compiler and analyzer diagnostics,
    /// with suppressions (such as the Z3 nullability suppressor) applied.
    /// </summary>
    public static async Task<ImmutableArray<Diagnostic>> AnalyzeSourcesAsync(
        IEnumerable<(string Path, string Source)> sources,
        params DiagnosticAnalyzer[] analyzers)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var trees = sources.Select(s => CSharpSyntaxTree.ParseText(s.Source, parseOptions, path: s.Path)).ToArray();

        var compilation = CSharpCompilation.Create(
            "AnalyzerTestAssembly",
            trees,
            CollectDefaultReferences(null),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        var withAnalyzers = compilation.WithAnalyzers(ImmutableArray.Create(analyzers));
        return await withAnalyzers.LocatedDiagnosticsAsync();
    }

    public static async Task<ImmutableArray<Diagnostic>> AnalyzeIncludingSuppressedAsync(
        string source,
        params DiagnosticAnalyzer[] analyzers)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var syntaxTree = CSharpSyntaxTree.ParseText(source, parseOptions, path: "TestInput.cs");
        var refs = CollectDefaultReferences(null);

        var compilation = CSharpCompilation.Create(
            "AnalyzerTestAssembly",
            [syntaxTree],
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        var options = new CompilationWithAnalyzersOptions(
            options: new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty, new DictionaryConfigOptionsProvider(new Dictionary<string, string>())),
            onAnalyzerException: null,
            concurrentAnalysis: true,
            logAnalyzerExecutionTime: false,
            reportSuppressedDiagnostics: true);

        var withAnalyzers = compilation.WithAnalyzers(ImmutableArray.Create(analyzers), options);
        return await withAnalyzers.LocatedDiagnosticsAsync();
    }

    /// <summary>
    /// One reference per assembly file, shared by every compilation in the test run. Roslyn references are immutable and safe to share;
    /// creating a new one per compilation read every loaded assembly again for each test program, and that churn pushed the Linux
    /// translation-validation shard past the runner's memory (#236).
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, MetadataReference> ReferenceByPath =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The VER1xx rules that are reported with no location on purpose, so that nothing in a source file can switch them
    /// off: the solver is missing, a Verifiable rule is suppressed, or unchecked code runs.
    /// </summary>
    private static readonly string[] LocationFreeRules = ["VER104", "VER107", "VER108", "VER110"];

    /// <summary>
    /// Every harness path reads its diagnostics here. #364: each VER1xx but <see cref="LocationFreeRules"/> names a place in
    /// the source, since a goal reported without one reads as "proved" to anyone who looks for errors by file and line.
    /// </summary>
    /// <param name="keepOpenTypes">False sets the refusal of open types aside: see <see cref="WithoutOpenTypes"/>.</param>
    internal static async Task<ImmutableArray<Diagnostic>> LocatedDiagnosticsAsync(
        this CompilationWithAnalyzers compilation,
        bool keepOpenTypes = false,
        System.Threading.CancellationToken cancellationToken = default)
    {
        var all = await compilation.GetAllDiagnosticsAsync(cancellationToken).ConfigureAwait(false);
        var diagnostics = keepOpenTypes ? all : all.WithoutOpenTypes();
        var lost = diagnostics.Where(d => d.Id.StartsWith("VER1", StringComparison.Ordinal) && !d.Location.IsInSource &&
            !LocationFreeRules.Contains(d.Id, StringComparer.Ordinal)).ToList();
        return lost.Count == 0
            ? diagnostics
            : throw new InvalidOperationException("Diagnostics with no source location:" + Environment.NewLine + string.Join(Environment.NewLine, lost));
    }

    /// <summary>
    /// The diagnostics but the refusals of a type that does not say what it holds (<c>object</c>, an interface, an unlimited
    /// <c>T</c>: decision 0019). Many tests give the checks behind that refusal such a type, to hold them to refuse or prove the
    /// right thing by themselves. With the refusal left in, a test that expects an error would pass whatever they do.
    /// The refusal has its own tests: <see cref="OpenTypeTests"/> and the corpus.
    /// </summary>
    internal static ImmutableArray<Diagnostic> WithoutOpenTypes(this ImmutableArray<Diagnostic> diagnostics) =>
        [.. diagnostics.Where(d => !IsOpenType(d))];

    /// <summary>Whether <paramref name="diagnostic"/> refuses a type that does not say what it holds.</summary>
    internal static bool IsOpenType(Diagnostic diagnostic) =>
        diagnostic.Properties.TryGetValue("FixKind", out var kind) && string.Equals(kind, "VER006_OpenType", StringComparison.Ordinal);

    internal static List<MetadataReference> CollectDefaultReferences(IEnumerable<MetadataReference>? extraReferences)
    {
        var refLocations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var refs = new List<MetadataReference>();
        void AddRef(string loc)
        {
            if (!string.IsNullOrEmpty(loc) && refLocations.Add(loc))
            {
                refs.Add(ReferenceByPath.GetOrAdd(loc, static l => MetadataReference.CreateFromFile(l)));
            }
        }

        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            // The stage-0 analyzer loaded by BootstrapKernelTests repeats the analyzer's type names; test inputs never reference it.
            if (!asm.IsDynamic && !string.IsNullOrEmpty(asm.Location) && asm.GetName().Name != BootstrapKernelTests.AssemblyName)
            {
                AddRef(asm.Location);
            }
        }

        AddRef(typeof(VerifiableAttribute).Assembly.Location);
        AddRef(typeof(ImmutableDictionary).Assembly.Location);
        AddRef(typeof(System.Text.RegularExpressions.Regex).Assembly.Location);

        if (extraReferences is not null)
        {
            refs.AddRange(extraReferences);
        }

        return refs;
    }

    /// <summary>
    /// The generators a library's build runs: the default ones and <see cref="VerifiedBuildGenerator"/>, which ships with
    /// the analyzers and tells other assemblies the build checked its code (#250).
    /// </summary>
    internal static List<ISourceGenerator> CreateLibraryGenerators() =>
        CreateDefaultGenerators([new VerifiedBuildGenerator().AsSourceGenerator()]);

    internal static List<ISourceGenerator> CreateDefaultGenerators(IEnumerable<ISourceGenerator>? extraGenerators)
    {
        var generators = new List<ISourceGenerator>
        {
            new TypeAliasGenerator().AsSourceGenerator(),
            new InboundPortGenerator().AsSourceGenerator(),
            new MapToGenerator().AsSourceGenerator(),
            new ContractMetadataGenerator().AsSourceGenerator(),
            // Dated rules (R6) and effects (R10), so corpus programs can use [ValueTable], [EffectiveFrom] and [Effects].
            new DatedRulesGenerator().AsSourceGenerator(),
            new EffectsGenerator().AsSourceGenerator(),
            // The entry guards (#323), which ship in the analyzers' assembly, as every build that runs the analyzers has them.
            new EntryGuardGenerator().AsSourceGenerator()
        };
        if (extraGenerators is not null)
        {
            generators.AddRange(extraGenerators);
        }

        return generators;
    }

    internal sealed class DictionaryConfigOptionsProvider(IReadOnlyDictionary<string, string> props) : AnalyzerConfigOptionsProvider
    {
        private readonly DictionaryConfigOptions _global = new(props);
        public override AnalyzerConfigOptions GlobalOptions => _global;
        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => _global;
        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => DictionaryConfigOptions.Empty;
    }

    private sealed class DictionaryConfigOptions(IReadOnlyDictionary<string, string> props) : AnalyzerConfigOptions
    {
        public static readonly DictionaryConfigOptions Empty = new(new Dictionary<string, string>());
        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value)
        {
            if (props.TryGetValue(key, out value)) return true;
            value = null;
            return false;
        }
    }
}
