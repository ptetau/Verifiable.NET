using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The review of #353 (#354, #355): generator output whose meaning another source generator changes, or which another
/// generator fakes, each with its CLR witness, and the controls that still prove.
/// <list type="bullet">
/// <item>#354: the metadata the <c>[MapTo]</c> and <c>[EffectiveFrom]</c> generators write for their own files was not
/// replayed, so another generator's output could change what it means.</item>
/// <item>#355: a file another generator adds under a hint name with <c>/</c> in it passed as a Verifiable generator's.</item>
/// </list>
/// </summary>
public partial class ConstrainedTemplateReviewTests
{
    // ----- #354: [MapTo] ---------------------------------------------------------------------------------------------------

    private const string MapToLibrary = """
        using Verifiable.Contracts;
        namespace T;
        [Verifiable] public sealed partial record Out2 { public long A { get; } public Out2(long A) { this.A = A; } }
        [Verifiable] public sealed record In(int A);
        [Verifiable] public static partial class Mapper { [MapTo] public static partial Out2 Good(In x); }
        """;

    /// <summary>An internal constructor that binds better to <c>new Out2(x.A)</c> (an <c>int</c>) than <c>Out2(long)</c>.</summary>
    private const string MapToOtherPart = """
        namespace T;
        public sealed partial record Out2 { internal Out2(int A, bool b = false) { this.A = 7; } }
        """;

    private const string MapToApp = """
        using Verifiable.Contracts;
        using T;
        namespace L;
        [Verifiable]
        public static class P
        {
            public static long Get(In i)
            {
                Spec.Requires(i is not null, "an input");
                Spec.Ensures<long>(r => r == i.A, "the projection copies A");
                return Mapper.Good(i).A;
            }
        }
        """;

    /// <summary>
    /// The <c>[MapTo]</c> generator sees only <c>Out2(long)</c> and writes the Body <c>new global::T.Out2(x.A)</c>; with the
    /// other generator's output the generated code binds to the internal <c>Out2(int, bool)</c>, which stores 7. The
    /// analyzer replays the generator on the whole compilation, which refuses the projection there, and fails the build.
    /// </summary>
    [Fact]
    public async Task MapToWithABetterOverloadFromAnotherGenerator_FailsTheLibrarysBuild()
    {
        var library = AnalyzerTestHarness.LibraryCompilation(MapToLibrary, "MapLib", buildProperties: null,
            [.. AnalyzerTestHarness.CreateLibraryGenerators(), Other(MapToOtherPart)], extraReferences: null);
        var diags = await library.WithAnalyzers([new ContractMetadataAuthorAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        Assert.True(diags.Any(d => d.Id == "VER108" && d.Severity == DiagnosticSeverity.Error &&
            d.GetMessage(CultureInfo.InvariantCulture).Contains("MapToGenerator", StringComparison.Ordinal)), Show(diags));
    }

    [Fact]
    public void MapToWithABetterOverloadFromAnotherGenerator_Witness()
    {
        var bytes = Emit(AnalyzerTestHarness.LibraryCompilation(MapToLibrary, "MapLib", buildProperties: null,
            [.. AnalyzerTestHarness.CreateLibraryGenerators(), Other(MapToOtherPart)], extraReferences: null));
        var p = Load(bytes, "MapLib", MapToApp);
        Assert.Equal(7L, Invoke(p, "Get", Activator.CreateInstance(LoadedType(p, "T.In"), 5)!));
    }

    /// <summary>
    /// The same constructor written in the project: the generator checks that its projection binds to the constructor it
    /// chose, so it refuses the projection rather than export a Body that binds to <c>Out2(long)</c> in the caller.
    /// </summary>
    [Fact]
    public void MapToWhoseProjectionBindsToAnotherConstructor_IsRefusedByTheGenerator()
    {
        var source = MapToLibrary + "\n" + MapToOtherPart.Replace("namespace T;", "", StringComparison.Ordinal);
        var (updated, diagnostics) = RunMapTo(source);
        Assert.Contains(diagnostics, d => d.Severity == DiagnosticSeverity.Error &&
            d.GetMessage(CultureInfo.InvariantCulture).Contains("binds to `T.Out2.Out2(int, bool)`", StringComparison.Ordinal));
        Assert.DoesNotContain(updated.SyntaxTrees, t => t.FilePath.EndsWith(".MapTo.g.cs", StringComparison.Ordinal));
    }

    /// <summary>
    /// A projection the generator builds on an internal constructor, while callers in other assemblies see only the
    /// public <c>Out2(long, long)</c> with the same parameter names.
    /// </summary>
    private const string InternalConstructorLibrary = """
        using Verifiable.Contracts;
        namespace T;
        [Verifiable] public sealed class Out2 { public long A { get; } internal Out2(int A, long B) { this.A = 7; } public Out2(long A, long B) { this.A = A; } }
        [Verifiable] public sealed record In(int A, long B);
        [Verifiable] public static partial class Mapper { [MapTo] public static partial Out2 Good(In x); }
        """;

    /// <summary>
    /// The generated code runs the internal <c>Out2(int, long)</c>; a caller would bind the exported Body to the public
    /// <c>Out2(long, long)</c> and prove <c>Get(i) == i.A</c>, where it runs as 7. A public mapping that binds to a member
    /// callers cannot see now exports no entries, so the caller cannot rely on it.
    /// </summary>
    [Fact]
    public async Task MapToThroughAConstructorCallersDoNotSee_IsNotExported()
    {
        var library = AnalyzerTestHarness.LibraryCompilation(InternalConstructorLibrary, "MapLib", buildProperties: null, generators: null, extraReferences: null);
        Assert.Contains(library.SyntaxTrees, t => t.FilePath.EndsWith(".MapTo.g.cs", StringComparison.Ordinal));
        Assert.DoesNotContain(BodyIds(library), id => id.Contains("Mapper.Good", StringComparison.Ordinal));

        var reference = AnalyzerTestHarness.CompileLibraryReference(InternalConstructorLibrary, "MapLib", buildProperties: null, AnalyzerTestHarness.CreateLibraryGenerators());
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(MapToApp, [reference], buildProperties: null, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.True(HasError(diags), Show(diags));

        var p = Load(Emit(library), "MapLib", MapToApp);
        Assert.Equal(7L, Invoke(p, "Get", Activator.CreateInstance(LoadedType(p, "T.In"), 5, 0L)!));
    }

    /// <summary>A projection the generator built on the base type's public <c>A</c>, where the code binds to a hiding internal one.</summary>
    [Fact]
    public void MapToWhoseInitializerBindsToAHidingMember_IsRefusedByTheGenerator()
    {
        const string source = """
            using Verifiable.Contracts;
            namespace T;
            public class OutBase { public long A { get; set; } }
            public sealed class Out2 : OutBase { internal new long A { get => 7; set { } } }
            [Verifiable] public sealed record In(int A);
            [Verifiable] public static partial class Mapper { [MapTo] public static partial Out2 Good(In x); }
            """;
        var (_, diagnostics) = RunMapTo(source);
        Assert.Contains(diagnostics, d => d.Severity == DiagnosticSeverity.Error &&
            d.GetMessage(CultureInfo.InvariantCulture).Contains("`A` in the projection binds to `T.Out2.A`", StringComparison.Ordinal));
    }

    /// <summary>The <c>[MapTo]</c> generator alone on <paramref name="source"/>: the compilation with its output, and its diagnostics.</summary>
    private static (Compilation Updated, System.Collections.Immutable.ImmutableArray<Diagnostic> Diagnostics) RunMapTo(string source)
    {
        var parseOptions = new Microsoft.CodeAnalysis.CSharp.CSharpParseOptions(Microsoft.CodeAnalysis.CSharp.LanguageVersion.Preview);
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("MapLib",
            [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(source, parseOptions)],
            AnalyzerTestHarness.CollectDefaultReferences(null),
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        Microsoft.CodeAnalysis.CSharp.CSharpGeneratorDriver.Create([new Verifiable.Generators.MapToGenerator().AsSourceGenerator()], parseOptions: parseOptions)
            .RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var diagnostics);
        return (updated, diagnostics);
    }

    private static System.Collections.Generic.List<string> BodyIds(Compilation library) =>
        library.Assembly.GetAttributes()
            .Where(a => a.AttributeClass?.Name == "VerifiableContractMetadataAttribute" && a.ConstructorArguments.Length >= 2 && a.ConstructorArguments[1].Value is "Body")
            .Select(a => a.ConstructorArguments[0].Value as string ?? "")
            .ToList();

    /// <summary>Control: without the other generator the library is accepted, a caller proves the projection, and it holds.</summary>
    [Fact]
    public async Task MapToWithoutTheOtherGenerator_IsAcceptedAndHolds()
    {
        var own = await AnalyzerTestHarness.LibraryCompilation(MapToLibrary, "MapLib", buildProperties: null, generators: null, extraReferences: null)
            .WithAnalyzers([new ContractMetadataAuthorAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        Assert.False(own.Any(d => d.Id is "VER108" or "AD0001"), Show(own));

        var reference = AnalyzerTestHarness.CompileLibraryReference(MapToLibrary, "MapLib", buildProperties: null, AnalyzerTestHarness.CreateLibraryGenerators());
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(MapToApp, [reference], buildProperties: null, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.False(HasError(diags), Show(diags));
        var p = Load(Emit(AnalyzerTestHarness.LibraryCompilation(MapToLibrary, "MapLib", buildProperties: null, generators: null, extraReferences: null)), "MapLib", MapToApp);
        Assert.Equal(5L, Invoke(p, "Get", Activator.CreateInstance(LoadedType(p, "T.In"), 5)!));
    }

    // ----- #354: [EffectiveFrom] -------------------------------------------------------------------------------------------

    private const string DatedLibrary = """
        using Verifiable.Contracts;
        using static T.Cfg;
        namespace T;
        public static class Cfg { public const int Bonus = 1; }
        [Verifiable]
        public static partial class Fees
        {
            [EffectiveFrom("2026-01-01", Rule = "Fee")]
            internal static int FeeV1(int x)
            {
                Spec.Requires(x >= 0 && x <= 1000, "a small fee");
                Spec.Ensures<int>(r => r == x + Bonus, "the bonus is added");
                return x + Bonus;
            }

            [EffectiveFrom("2026-07-01", Rule = "Fee")]
            internal static int FeeV2(int x)
            {
                Spec.Requires(x >= 0 && x <= 1000, "a small fee");
                Spec.Ensures<int>(r => r == x + Bonus, "the bonus is added");
                return x + Bonus;
            }
        }
        """;

    /// <summary>A constant in the rules' class, which the versions and the dispatcher's copied contracts bind to before <c>Cfg.Bonus</c>.</summary>
    private const string DatedOtherPart = """
        namespace T;
        public static partial class Fees { private const int Bonus = 2; }
        """;

    private const string DatedApp = """
        using Verifiable.Contracts;
        using T;
        namespace L;
        [Verifiable]
        public static class P
        {
            public static int Get()
            {
                Spec.Ensures<int>(r => r == 6, "five plus the bonus");
                return Fees.Fee(new System.DateOnly(2026, 8, 1), 5);
            }
        }
        """;

    /// <summary>
    /// The <c>[EffectiveFrom]</c> generator exports the dispatcher's contracts as it binds them without the other
    /// generator's output (<c>r == x + Cfg.Bonus</c>, one); with that output the versions add <c>Fees.Bonus</c>, two. The
    /// analyzer replays the generator on the whole compilation and fails the build.
    /// </summary>
    [Fact]
    public async Task EffectiveFromWithAConstantFromAnotherGenerator_FailsTheLibrarysBuild()
    {
        var library = AnalyzerTestHarness.LibraryCompilation(DatedLibrary, "DatedLib", buildProperties: null,
            [.. AnalyzerTestHarness.CreateLibraryGenerators(), Other(DatedOtherPart)], extraReferences: null);
        var diags = await library.WithAnalyzers([new ContractMetadataAuthorAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        Assert.True(diags.Any(d => d.Id == "VER108" && d.Severity == DiagnosticSeverity.Error &&
            d.GetMessage(CultureInfo.InvariantCulture).Contains("DatedRulesGenerator", StringComparison.Ordinal)), Show(diags));
    }

    [Fact]
    public async Task EffectiveFromWithAConstantFromAnotherGenerator_Witness()
    {
        // What a caller proves from the build the generator wrote (the analyzer's VER108 aside), and what runs.
        ISourceGenerator[] generators = [.. AnalyzerTestHarness.CreateLibraryGenerators(), Other(DatedOtherPart)];
        var reference = AnalyzerTestHarness.CompileLibraryReference(DatedLibrary, "DatedLib", buildProperties: null, generators);
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(DatedApp, [reference], buildProperties: null, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.False(HasError(diags), Show(diags));
        var bytes = Emit(AnalyzerTestHarness.LibraryCompilation(DatedLibrary, "DatedLib", buildProperties: null, generators, extraReferences: null));
        Assert.Equal(7, Invoke(Load(bytes, "DatedLib", DatedApp), "Get"));
    }

    /// <summary>Control: without the other generator the library is accepted, a caller proves the fee, and it holds.</summary>
    [Fact]
    public async Task EffectiveFromWithoutTheOtherGenerator_IsAcceptedAndHolds()
    {
        var own = await AnalyzerTestHarness.LibraryCompilation(DatedLibrary, "DatedLib", buildProperties: null, generators: null, extraReferences: null)
            .WithAnalyzers([new ContractMetadataAuthorAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        Assert.False(own.Any(d => d.Id is "VER108" or "AD0001"), Show(own));

        var reference = AnalyzerTestHarness.CompileLibraryReference(DatedLibrary, "DatedLib", buildProperties: null, AnalyzerTestHarness.CreateLibraryGenerators());
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(DatedApp, [reference], buildProperties: null, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.False(HasError(diags), Show(diags));
        var bytes = Emit(AnalyzerTestHarness.LibraryCompilation(DatedLibrary, "DatedLib", buildProperties: null, generators: null, extraReferences: null));
        Assert.Equal(6, Invoke(Load(bytes, "DatedLib", DatedApp), "Get"));
    }

    // ----- #355: a hint name that poses as a Verifiable generator's path ---------------------------------------------------

    /// <summary>The const-shadowing case of #353, delivered in a stamped file whose hint name ends in a Verifiable generator's path.</summary>
    private static ISourceGenerator Spoof(string hintName) =>
        new OtherGenerator(hintName, Verifiable.Shared.GeneratorOutputMarker.Stamp(
            "namespace T;\npublic readonly partial struct Box { private const int Seed = 2; }\n")).AsSourceGenerator();

    public static TheoryData<string> SpoofedHints =>
    [
        "Verifiable.Generators/Verifiable.Generators.TypeAliasGenerator/Spoof.Refined.g.cs",
        "Verifiable.Generators/Verifiable.Generators.MapToGenerator/Spoof.MapTo.g.cs",
        "Verifiable.Generators/Verifiable.Generators.ContractMetadataGenerator/Verifiable.ContractMetadata.g.cs",
        "Verifiable.Analyzers/Verifiable.Analyzers.VerifiedBuildGenerator/VerifiableCheckedBuild.g.cs",
    ];

    /// <summary>
    /// A file another generator adds at a Verifiable generator's path, with a stamp it computed, is not what any Verifiable
    /// generator writes for this project: the analyzer, which replays them, fails the build.
    /// </summary>
    [Theory]
    [MemberData(nameof(SpoofedHints))]
    public async Task OutputPosingAsAVerifiableGenerators_FailsTheLibrarysBuild(string hint)
    {
        var library = AnalyzerTestHarness.LibraryCompilation(SeedLibrary, "BoxLib", buildProperties: null,
            [.. AnalyzerTestHarness.CreateLibraryGenerators(), Spoof(hint)], extraReferences: null);
        Assert.Contains(library.SyntaxTrees, t => IsAt(t, hint));
        var diags = await library.WithAnalyzers([new ContractMetadataAuthorAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        Assert.True(diags.Any(d => d.Id == "VER108" && d.Severity == DiagnosticSeverity.Error), hint + ":\n" + Show(diags));
    }

    [Theory]
    [MemberData(nameof(SpoofedHints))]
    public void OutputPosingAsAVerifiableGenerators_Witness(string hint)
    {
        var bytes = Emit(AnalyzerTestHarness.LibraryCompilation(SeedLibrary, "BoxLib", buildProperties: null,
            [.. AnalyzerTestHarness.CreateLibraryGenerators(), Spoof(hint)], extraReferences: null));
        Assert.True(Invoke(Load(bytes, "BoxLib", BindingApp), "Get") is 2, hint);
    }

    /// <summary>The report names why: the spoofed file's path has a part more than the genuine files'.</summary>
    [Theory]
    [MemberData(nameof(SpoofedHints))]
    public async Task OutputPosingAsAVerifiableGenerators_IsReportedForItsPath(string hint)
    {
        var library = AnalyzerTestHarness.LibraryCompilation(SeedLibrary, "BoxLib", buildProperties: null,
            [.. AnalyzerTestHarness.CreateLibraryGenerators(), Spoof(hint)], extraReferences: null);
        await AssertReportedForItsPath(library, hint);
    }

    /// <summary>
    /// The same with the paths Roslyn writes on Windows: a drive, '\' between the folders, and the hint's own '/' kept as
    /// written or turned into '\' too. Either way the spoofed file has more parts than the genuine files.
    /// </summary>
    [Theory]
    [MemberData(nameof(SpoofedHintsOnWindows))]
    public async Task OutputPosingAsAVerifiableGenerators_IsReportedForItsWindowsPath(string hint, bool hintSeparatorsToo)
    {
        var library = AnalyzerTestHarness.LibraryCompilation(SeedLibrary, "BoxLib", buildProperties: null,
            [.. AnalyzerTestHarness.CreateLibraryGenerators(), Spoof(hint)], extraReferences: null);
        var onWindows = OnWindows(library, hintSeparatorsToo);
        Assert.All(onWindows.SyntaxTrees, t => Assert.StartsWith(@"C:\Src\Lib\obj\generated\", t.FilePath, StringComparison.Ordinal));
        await AssertReportedForItsPath(onWindows, hint);
    }

    public static TheoryData<string, bool> SpoofedHintsOnWindows
    {
        get
        {
            var data = new TheoryData<string, bool>();
            foreach (var hint in SpoofedHints)
            {
                data.Add(hint, false);
                data.Add(hint, true);
            }

            return data;
        }
    }

    private static async Task AssertReportedForItsPath(Compilation library, string hint)
    {
        var spoofed = library.SyntaxTrees.Single(t => IsAt(t, hint));
        Assert.True(VerifiableSymbolHelpers.IsVerifiableGeneratorOutput(spoofed) || VerifiableSymbolHelpers.IsVerifiedBuildOutput(spoofed), spoofed.FilePath);
        var diags = await library.WithAnalyzers([new ContractMetadataAuthorAnalyzer()]).GetAnalyzerDiagnosticsAsync().ConfigureAwait(false);
        Assert.Single(diags, d => d.Id == "VER108" && d.Location.SourceTree == spoofed &&
            d.GetMessage(CultureInfo.InvariantCulture).Contains("its path has more parts than the other Verifiable generator files'", StringComparison.Ordinal));
    }

    /// <summary>
    /// Whether <paramref name="tree"/> is the file <see cref="OtherGenerator"/> added under <paramref name="hint"/>, in its
    /// own folder, whichever separators its path has.
    /// </summary>
    private static bool IsAt(SyntaxTree tree, string hint) =>
        tree.FilePath.Replace('\\', '/').EndsWith(typeof(OtherGenerator).FullName + "/" + hint, StringComparison.Ordinal);

    /// <summary>
    /// <paramref name="library"/> with the generated files' paths as Roslyn writes them on Windows: under a drive's folder,
    /// with '\' between the folders (Path.Combine) and, when <paramref name="hintSeparatorsToo"/>, in the hint name too.
    /// </summary>
    private static Compilation OnWindows(Compilation library, bool hintSeparatorsToo) =>
        library.RemoveAllSyntaxTrees().AddSyntaxTrees(library.SyntaxTrees.Select(t =>
        {
            var parts = t.FilePath.Split('/');
            var path = parts.Length < 3 || hintSeparatorsToo
                ? string.Join('\\', parts)
                : parts[0] + "\\" + parts[1] + "\\" + string.Join('/', parts.Skip(2));
            return t.WithFilePath(@"C:\Src\Lib\obj\generated\" + path);
        }));

    // ----- #355: the contract metadata file at its genuine path, with an entry the generator did not write -------------------

    /// <summary>
    /// <c>Get</c> returns 7, and its contract says only that the result is not negative; its body calls a private method,
    /// so it is not exported and callers know <c>Get</c> by its contract alone.
    /// </summary>
    private const string ForgeLibrary = """
        using Verifiable.Contracts;
        namespace T;
        [Verifiable]
        public static class Lib
        {
            public static int Get()
            {
                Spec.Ensures<int>(r => r >= 0, "not negative");
                return Seven();
            }

            private static int Seven() => 7;
        }
        """;

    private const string ForgeApp = """
        using Verifiable.Contracts;
        namespace L;
        [Verifiable]
        public static class P
        {
            public static int Get()
            {
                Spec.Ensures<int>(r => r == 6, "six");
                return T.Lib.Get();
            }
        }
        """;

    private const string ForgedEntry =
        "[assembly: global::Verifiable.Contracts.VerifiableContractMetadata(\"M:T.Lib.Get\", \"Ensures\", \"__verifiable_result == 6\", \"not negative\", " +
        "ExprTree = \"{\\\"op\\\":\\\"eq\\\",\\\"type\\\":\\\"bool\\\",\\\"left\\\":{\\\"op\\\":\\\"result\\\",\\\"type\\\":\\\"int\\\",\\\"name\\\":\\\"r\\\"}," +
        "\\\"right\\\":{\\\"op\\\":\\\"const\\\",\\\"type\\\":\\\"int\\\",\\\"value\\\":\\\"6\\\"}}\")]";

    public static TheoryData<string> MetadataForgeries => ["leading space", "split line", "second file"];

    /// <summary>
    /// The library as another generator would leave it that is named and placed like <c>ContractMetadataGenerator</c>
    /// (same assembly and type name, so the same path), with a stamp it computed: the genuine entries and one more that
    /// says <c>Get</c> returns 6, written with a space before it, over two lines, or in a second file at the same path.
    /// </summary>
    private static Compilation ForgeMetadata(Compilation library, string how)
    {
        var genuine = library.SyntaxTrees.Single(t => t.FilePath.Replace('\\', '/').EndsWith(
            "Verifiable.Generators.ContractMetadataGenerator/Verifiable.ContractMetadata.g.cs", StringComparison.Ordinal));
        var text = genuine.GetText().ToString();
        var body = text.Substring(text.IndexOf('\n', StringComparison.Ordinal) + 1);
        var forged = how switch
        {
            "leading space" => body + " " + ForgedEntry + "\n",
            "split line" => body + ForgedEntry.Replace("\"Ensures\", ", "\"Ensures\",\n    ", StringComparison.Ordinal) + "\n",
            _ => "// <auto-generated />\n" + ForgedEntry + "\n",
        };
        var tree = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(Verifiable.Shared.GeneratorOutputMarker.Stamp(forged), (Microsoft.CodeAnalysis.CSharp.CSharpParseOptions)genuine.Options, genuine.FilePath);
        return how == "second file" ? library.AddSyntaxTrees(tree) : library.ReplaceSyntaxTree(genuine, tree);
    }

    /// <summary>The analyzer compares the whole file with what the generator writes, so the forged entry fails the build.</summary>
    [Theory]
    [MemberData(nameof(MetadataForgeries))]
    public async Task MetadataFileWithAnEntryTheGeneratorDidNotWrite_FailsTheLibrarysBuild(string how)
    {
        var library = ForgeMetadata(AnalyzerTestHarness.LibraryCompilation(ForgeLibrary, "ForgeLib", buildProperties: null, generators: null, extraReferences: null), how);
        Assert.Contains(library.SyntaxTrees, VerifiableSymbolHelpers.IsVerifiableGeneratorOutput);
        var diags = await library.WithAnalyzers([new ContractMetadataAuthorAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        Assert.True(diags.Any(d => d.Id == "VER108" && d.Severity == DiagnosticSeverity.Error &&
            d.GetMessage(CultureInfo.InvariantCulture).Contains("Verifiable generator ContractMetadataGenerator", StringComparison.Ordinal)), how + ":\n" + Show(diags));
    }

    /// <summary>Witness: a caller believes the forged entry and proves <c>Get() == 6</c>; it returns 7.</summary>
    [Theory]
    [MemberData(nameof(MetadataForgeries))]
    public async Task MetadataFileWithAnEntryTheGeneratorDidNotWrite_Witness(string how)
    {
        var bytes = Emit(ForgeMetadata(AnalyzerTestHarness.LibraryCompilation(ForgeLibrary, "ForgeLib", buildProperties: null, generators: null, extraReferences: null), how));
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(ForgeApp, [MetadataReference.CreateFromImage(bytes)], buildProperties: null, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.False(HasError(diags), how + ":\n" + Show(diags));
        Assert.Equal(7, Invoke(Load(bytes, "ForgeLib", ForgeApp), "Get"));
    }

    /// <summary>Control: the genuine library passes, and a caller cannot prove <c>Get() == 6</c> from it.</summary>
    [Fact]
    public async Task MetadataFileAsTheGeneratorWritesIt_IsAcceptedAndCallersDoNotOverprove()
    {
        var library = AnalyzerTestHarness.LibraryCompilation(ForgeLibrary, "ForgeLib", buildProperties: null, generators: null, extraReferences: null);
        var own = await library.WithAnalyzers([new ContractMetadataAuthorAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        Assert.False(own.Any(d => d.Id is "VER108" or "AD0001"), Show(own));
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(ForgeApp, [MetadataReference.CreateFromImage(Emit(library))], buildProperties: null, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.True(HasError(diags), Show(diags));
    }

    /// <summary>
    /// Each generator's folder takes only its own kinds of file (#355), and together they are every kind the exemption list
    /// classifies (<see cref="Verifiable.Shared.GeneratedCodeExemptions"/>).
    /// </summary>
    [Fact]
    public void GeneratorHintEnds_AreTheClassifiedKinds()
    {
        var ends = VerifiableSymbolHelpers.GeneratorHintEnds.SelectMany(g => g.HintEnds).ToList();
        foreach (var suffix in Verifiable.Shared.GeneratedCodeExemptions.AllHintSuffixes)
        {
            Assert.Contains(ends, end => end.EndsWith(suffix, StringComparison.Ordinal));
        }

        Assert.All(ends, end => Assert.Contains(Verifiable.Shared.GeneratedCodeExemptions.AllHintSuffixes, suffix => end.EndsWith(suffix, StringComparison.Ordinal)));
        Assert.Null(VerifiableSymbolHelpers.VerifiableGeneratorOf("Verifiable.Generators/Verifiable.Generators.MapToGenerator/X.Refined.g.cs"));
        Assert.Null(VerifiableSymbolHelpers.VerifiableGeneratorOf("Verifiable.Generators/Verifiable.Generators.Other/X.MapTo.g.cs"));
        Assert.Null(VerifiableSymbolHelpers.VerifiableGeneratorOf("Verifiable.Generators/Verifiable.Generators.ContractMetadataGenerator/X.ContractMetadata.g.cs"));
        Assert.Equal("MapToGenerator", VerifiableSymbolHelpers.VerifiableGeneratorOf("/obj/Verifiable.Generators/Verifiable.Generators.MapToGenerator/X.MapTo.g.cs"));
        Assert.Equal("DatedRulesGenerator", VerifiableSymbolHelpers.VerifiableGeneratorOf(@"C:\obj\Verifiable.Generators\Verifiable.Generators.DatedRulesGenerator\Fees.Fee.Dated.ContractMetadata.g.cs"));
    }

    /// <summary>
    /// Control: every file the Verifiable generators write for a project that uses them all is what the analyzer's replay
    /// gives, so a normal build has no VER108, and another generator's unrelated output changes nothing.
    /// </summary>
    [Theory]
    [InlineData("\n", false)]
    [InlineData("\r\n", false)]
    [InlineData("\n", true)]
    [InlineData("\r\n", true)]
    public async Task EveryVerifiableGenerator_ReplaysToTheSameText(string lineEnd, bool onWindowsPaths)
    {
        const string source = """
            using System.Threading.Tasks;
            using Verifiable.Contracts;
            namespace T;
            [TypeAlias<int>("not negative")]
            public readonly partial record struct Count { public static bool IsValid(int value) => value >= 0; }
            [Refined<string>("A name is not empty.")]
            public readonly partial record struct Name { public static bool IsValid(string value) => !string.IsNullOrEmpty(value); }
            public sealed record Order(int Id, int Qty);
            public static class Orders { [InboundPort] public static Order Accept(Order order) => order; }
            [Effects] public partial interface IMail { void Send(string to); Task FlushAsync(); }
            [Verifiable] public sealed partial record Out2 { public long A { get; } public Out2(long A) { this.A = A; } }
            [Verifiable] public sealed record In(int A);
            [Verifiable] public static partial class Mapper { [MapTo] public static partial Out2 Good(In x); }
            [Verifiable] [MapTo(typeof(Out2))] public sealed record Src(long A);
            [Verifiable] [ValueTable("2026-01-01", 100)] [ValueTable("2026-07-01", 120)] public static partial class BaseFee;
            [Verifiable]
            public static partial class Fees
            {
                [EffectiveFrom("2026-01-01", Rule = "Fee")]
                public static int FeeV1(int x) { Spec.Requires(x >= 0 && x <= 1000, "small"); Spec.Ensures<int>(r => r == x + 1, "plus one"); return x + 1; }
                [EffectiveFrom("2026-07-01", Rule = "Fee")]
                public static int FeeV2(int x) { Spec.Requires(x >= 0 && x <= 1000, "small"); Spec.Ensures<int>(r => r == x + 2, "plus two"); return x + 2; }
            }
            """;
        var library = AnalyzerTestHarness.LibraryCompilation(source.ReplaceLineEndings(lineEnd), "AllLib", buildProperties: null,
            [.. AnalyzerTestHarness.CreateLibraryGenerators(), Other("namespace Elsewhere;\npublic static class Unrelated { public const int Seed = 2; }")], extraReferences: null);
        library = onWindowsPaths ? OnWindows(library, hintSeparatorsToo: false) : library;
        Assert.True(library.SyntaxTrees.Where(VerifiableSymbolHelpers.IsVerifiableGeneratorOutput).Skip(9).Any(),
            string.Join("\n", library.SyntaxTrees.Select(t => t.FilePath)));
        var diags = await library.WithAnalyzers([new ContractMetadataAuthorAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        Assert.False(diags.Any(d => d.Id is "VER108" or "AD0001"), Show(diags));
    }
}
