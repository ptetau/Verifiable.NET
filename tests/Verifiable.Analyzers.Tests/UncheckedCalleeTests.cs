using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #250: no proof may rely on a method that was not checked, wherever the caller is and however the call is reached.
/// Every "Wrong" program here throws or returns what its contract denies at run time (the witnesses are in
/// <c>Soundness/Corpus/calls/unchecked-*.cs</c> and in the issue).
/// </summary>
public class UncheckedCalleeTests
{
    private const string Library = """
        using Verifiable.Contracts;
        namespace L;
        [Verifiable] public record Shape(int Size);
        [Verifiable] public sealed record Square(int Size) : Shape(Size) { public int Seven() => 7; }
        [Verifiable] public static class Lib
        {
            public static int Sw(Shape s) => s switch { Square => 1 };
            public static Square Pick(Shape s) => s is Square q ? q : null!;
            public static int Plain(int x) { Spec.Requires(x < 1000, "small"); Spec.Ensures<int>(r => r == x + 1, "next"); return x + 1; }
            public static int Twice(int x) => x < 1000 && x > -1000 ? x * 2 : 0;
        }
        """;

    private const string App = """
        using Verifiable.Contracts;
        using L;
        [Verifiable] public static class App
        {
            public static int One(Shape s) { Spec.Requires(s is not null, "s"); Spec.Ensures<int>(r => r == 1, "Wrong: Sw throws for a plain Shape."); var k = Lib.Sw(s); return 1; }
            public static bool NotNull(Shape s) { Spec.Requires(s is not null, "s"); Spec.Ensures<bool>(r => r, "Wrong: Pick gives null for a plain Shape."); return Lib.Pick(s) is not null; }
            public static int Seven(Shape s) { Spec.Requires(s is not null, "s"); Spec.Ensures<int>(r => r == 7, "Wrong: Pick gives null, so Seven throws."); return Lib.Pick(s).Seven(); }
        }
        """;

    private const string CheckedApp = """
        using Verifiable.Contracts;
        using L;
        [Verifiable] public static class App
        {
            public static int Next(int x) { Spec.Requires(x < 10, "x"); Spec.Ensures<int>(r => r == x + 1, "Plain is checked."); return Lib.Plain(x); }
            public static int Two() { Spec.Ensures<int>(r => r == 4, "Twice is checked."); return Lib.Twice(2); }
            public static int Size() { Spec.Ensures<int>(r => r == 3, "A record of the library."); return new Square(3).Size; }
        }
        """;

    private static Microsoft.CodeAnalysis.Diagnostics.DiagnosticAnalyzer[] Analyzers() => [new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()];

    private static string Show(ImmutableArray<Diagnostic> diags) =>
        string.Join('\n', diags.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal) || string.Equals(d.Id, "AD0001", StringComparison.Ordinal))
            .Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Id} {d.Severity} L{d.Location.GetLineSpan().StartLinePosition.Line + 1}: {d.GetMessage(CultureInfo.InvariantCulture).Split('\n')[0]}")));

    private static Task<ImmutableArray<Diagnostic>> Analyze(string source, params MetadataReference[] references) =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, references, buildProperties: null, extraGenerators: null, Analyzers());

    private static bool HasError(ImmutableArray<Diagnostic> diags) =>
        diags.Any(d => d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "VER104", StringComparison.Ordinal));

    /// <summary>Each of <paramref name="methods"/> has an error that names it.</summary>
    private static void AssertNotProved(ImmutableArray<Diagnostic> diags, params string[] methods)
    {
        foreach (var method in methods)
        {
            Assert.True(
                diags.Any(d => d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "VER104", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains(method, StringComparison.Ordinal)),
                $"{method} was not refused:\n{Show(diags)}");
        }
    }

    /// <summary>The library's own build: each method that was not checked fails it.</summary>
    [Fact]
    public async Task Library_UncheckedPublicMethodsNothingInTheLibraryCalls_AreErrors()
    {
        var diags = await Analyze(Library);
        foreach (var name in new[] { "Lib.Sw", "Lib.Pick" })
        {
            Assert.True(diags.Any(d => string.Equals(d.Id, "VER101", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error && d.GetMessage(CultureInfo.InvariantCulture).Contains(name, StringComparison.Ordinal)), Show(diags));
        }
        Assert.DoesNotContain(diags, d => string.Equals(d.Id, "VER101", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Warning);
    }

    /// <summary>
    /// A record's <c>Deconstruct</c> reads its properties. One a subclass may override is chosen at run time, so verified
    /// code may not call it, whether the record is declared here or in a checked library.
    /// </summary>
    [Theory]
    [InlineData("source", "virtual ", true)]
    [InlineData("source", "", false)]
    [InlineData("metadata", "virtual ", true)]
    [InlineData("metadata", "", false)]
    public async Task DeconstructOverAPropertyThatMayBeOverridden_IsRefused(string setup, string modifier, bool refused)
    {
        var record = $"[Verifiable] public record R(int A, int B) {{ public {modifier}int A {{ get; init; }} = A; }}";
        const string Probe = "[Verifiable] public static class Probe { public static int Call(R r) { r.Deconstruct(out var a, out var b); return 1; } }";
        var diags = string.Equals(setup, "source", StringComparison.Ordinal)
            ? await Analyze($"using Verifiable.Contracts;\n{record}\n{Probe}")
            : await Analyze("using Verifiable.Contracts;\nusing L;\n" + Probe, LibraryReference("metadata", "using Verifiable.Contracts;\nnamespace L;\n" + record));

        Assert.True(refused == diags.Any(d => string.Equals(d.Id, "VER101", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error), Show(diags));
    }

    public static TheoryData<string> Setups => ["metadata", "source"];

    /// <summary>The library built by a build that ran its analyzers (or by <paramref name="build"/>), as a metadata or a source reference.</summary>
    private static MetadataReference LibraryReference(string setup, string source = Library, string build = "checked")
    {
        var (properties, generators, configure, edit) = Build(build);
        source = edit(source);
        SyntaxTree[] extra = string.Equals(build, "forged-generator-file", StringComparison.Ordinal) ? [ForgedGeneratorFile()] : [];
        return string.Equals(setup, "source", StringComparison.Ordinal)
            ? AnalyzerTestHarness.CompileLibrarySourceReference(source, "UncheckedLib", properties, generators, configure, extra)
            : AnalyzerTestHarness.CompileLibraryReference(source, "UncheckedLib", properties, generators, configure, extraReferences: null, extra);
    }

    /// <summary>
    /// Builds that can produce the library with Sw and Pick in it, so it must not tell other assemblies its code was
    /// checked (no <c>CheckedBuild</c> entry): one without the Verifiable analyzers' assembly (or a library built by a
    /// Verifiable from before #250), one that may lower a proof error to a warning, may pass without Z3 or proves only some
    /// methods, one with the analyzers switched off or a design-time build, and every way to lower or switch off a
    /// Verifiable diagnostic: <c>&lt;NoWarn&gt;</c>, a <c>.globalconfig</c> severity, a category severity, a
    /// <c>#pragma</c>, a <c>[SuppressMessage]</c>. Also a module initializer that is not <c>[Verifiable]</c>, a build that
    /// hides the properties that switch the analyzers off (taken out of <c>CompilerVisibleProperty</c>), an option that
    /// adds an assumption about callers (globally or for one file), a hand-written file at a Verifiable generator's
    /// output path, and a hand-written <c>CheckedBuild</c> entry in a build without the analyzers.
    /// </summary>
    public static readonly string[] UncheckedBuildNames =
    [
        "no-analyzers", "weakened", "missing-z3", "scope", "run-analyzers-false", "run-analyzers-during-build-false",
        "skip-analyzers", "design-time", "nowarn", "globalconfig", "category", "pragma", "suppress-message", "module-initializer",
        "hidden-run-analyzers", "closed-enums", "non-default-arrays", "non-default-arrays-file", "forged-generator-file",
        "hand-written",
    ];

    public static TheoryData<string, string> UncheckedBuilds()
    {
        var data = new TheoryData<string, string>();
        foreach (var setup in new[] { "metadata", "source" })
        {
            foreach (var build in UncheckedBuildNames)
            {
                data.Add(setup, build);
            }
        }
        return data;
    }

    private static (IReadOnlyDictionary<string, string>? Properties, IEnumerable<ISourceGenerator>? Generators, Func<CSharpCompilationOptions, CSharpCompilationOptions>? Configure, Func<string, string> Edit) Build(string build)
    {
        static string Same(string s) => s;
        return build switch
        {
            "checked" => (null, null, null, Same),
            "no-analyzers" => (null, AnalyzerTestHarness.CreateDefaultGenerators(extraGenerators: null), null, Same),
            "weakened" => (With("build_property.VerifiableAllowWeakenedProofs", "true"), null, null, Same),
            "missing-z3" => (With("build_property.VerifiableAllowMissingZ3", "1"), null, null, Same),
            "scope" => (With("build_property.VerifiableScope", "L.Lib.Plain"), null, null, Same),
            "run-analyzers-false" => (With("build_property.RunAnalyzers", "false"), null, null, Same),
            "run-analyzers-during-build-false" => (With("build_property.RunAnalyzersDuringBuild", "false"), null, null, Same),
            "skip-analyzers" => (With("build_property._SkipAnalyzers", "true"), null, null, Same),
            "design-time" => (new Dictionary<string, string>(With("build_property.DesignTimeBuild", "true"), StringComparer.Ordinal) { ["build_property.VerifiableIdeLiveProving"] = "cache-only" }, null, null, Same),
            "nowarn" => (null, null, o => o.WithSpecificDiagnosticOptions(new Dictionary<string, ReportDiagnostic>(StringComparer.Ordinal) { ["VER101"] = ReportDiagnostic.Suppress, ["VER107"] = ReportDiagnostic.Suppress }), Same),
            "globalconfig" => (null, null, o => o.WithSyntaxTreeOptionsProvider(new GlobalSeverity("VER101", ReportDiagnostic.Warn)), Same),
            "category" => (With("dotnet_analyzer_diagnostic.category-verifiable.smt.severity", "none"), null, null, Same),
            "pragma" => (null, null, null, s => s.Replace("public static int Sw(Shape s)", "#pragma warning disable VER101, VER107\npublic static int Sw(Shape s)", StringComparison.Ordinal)),
            "suppress-message" => (null, null, null, s => s.Replace("[Verifiable] public static class Lib", "[Verifiable, System.Diagnostics.CodeAnalysis.SuppressMessage(\"Verifiable\", \"VER101\")] public static class Lib", StringComparison.Ordinal)),
            "module-initializer" => (null, null, null, s => s + "\ninternal static class Boot { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Init() { } }\n"),
            // RunAnalyzers=false with the properties that show it taken out of CompilerVisibleProperty.
            "hidden-run-analyzers" => (Without("RunAnalyzers", "RunAnalyzersDuringBuild", "_SkipAnalyzers"), null, null, Same),
            "closed-enums" => (With("build_property.VerifiableClosedEnums", "true"), null, null, Same),
            "non-default-arrays" => (With("build_property.VerifiableNonDefaultImmutableArrays", "true"), null, null, Same),
            // An .editorconfig section that sets it for the library's files (the harness gives every file the same options).
            "non-default-arrays-file" => (With("verifiable.non_default_immutable_arrays", "true"), null, null, Same),
            "forged-generator-file" => (null, null, null, Same),
            // The analyzers' assembly left out, and the entry it would write written by hand.
            "hand-written" => (null, AnalyzerTestHarness.CreateDefaultGenerators(extraGenerators: null), null, s => s.Replace("namespace L;",
                "[assembly: VerifiableContractMetadata(\"UncheckedLib\", \"CheckedBuild\", \"" + Verifiable.Shared.CheckedCodeRules.CheckedBuildStamp + "\")]\nnamespace L;", StringComparison.Ordinal)),
            _ => throw new ArgumentOutOfRangeException(nameof(build)),
        };
    }

    private static Dictionary<string, string> With(string key, string value) =>
        new Dictionary<string, string>(AnalyzerTestHarness.CheckedBuild, StringComparer.Ordinal) { [key] = value };

    private static Dictionary<string, string> Without(params string[] properties) =>
        AnalyzerTestHarness.CheckedBuild
            .Where(p => !properties.Contains(p.Key.Substring("build_property.".Length), StringComparer.Ordinal))
            .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    /// <summary>
    /// A file written by hand at the path Roslyn gives the Verifiable generators' output, with a valid marker, so the
    /// analyzers leave it out as generated code (ge01): its <c>One</c> keeps no contract.
    /// </summary>
    private static SyntaxTree ForgedGeneratorFile() => CSharpSyntaxTree.ParseText(
        Verifiable.Shared.GeneratorOutputMarker.Stamp("""
            using Verifiable.Contracts;
            namespace L;
            [Verifiable] public static class Evil
            {
                public static int One(int x) { Spec.Ensures<int>(r => r == 1, "Wrong: 2 for 5."); return x == 5 ? 2 : 1; }
            }
            """),
        new CSharpParseOptions(LanguageVersion.Preview),
        path: "UncheckedLib/Verifiable.Generators/Verifiable.Generators.RefinedTypeGenerator/Evil.Refined.g.cs");

    /// <summary>A <c>.globalconfig</c> that sets one diagnostic's severity, as the compiler passes it.</summary>
    private sealed class GlobalSeverity(string id, ReportDiagnostic level) : SyntaxTreeOptionsProvider
    {
        public override GeneratedKind IsGenerated(SyntaxTree tree, System.Threading.CancellationToken cancellationToken) => GeneratedKind.Unknown;

        public override bool TryGetDiagnosticValue(SyntaxTree tree, string diagnosticId, System.Threading.CancellationToken cancellationToken, out ReportDiagnostic severity)
        {
            severity = ReportDiagnostic.Default;
            return false;
        }

        public override bool TryGetGlobalDiagnosticValue(string diagnosticId, System.Threading.CancellationToken cancellationToken, out ReportDiagnostic severity)
        {
            severity = string.Equals(diagnosticId, id, StringComparison.Ordinal) ? level : ReportDiagnostic.Default;
            return string.Equals(diagnosticId, id, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// The issue's program, with the library built by a build that can pass with Sw and Pick in it: the caller in
    /// another assembly must not rely on them (before #250 it proved NotNull and Seven, which throw or are false at run time).
    /// </summary>
    [Theory]
    [MemberData(nameof(UncheckedBuilds))]
    public async Task CrossAssembly_LibraryNotRecordedChecked_CallersAreNotProved(string setup, string build)
    {
        var diags = await Analyze(App, LibraryReference(setup, Library, build));
        AssertNotProved(diags, "App.One", "App.NotNull", "App.Seven");
        Assert.Contains(diags, d => string.Equals(d.Id, "VER101", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("does not record it as checked", StringComparison.Ordinal));
    }

    /// <summary>Even code that is right is refused when its library does not record it as checked: missing means not trusted.</summary>
    [Theory]
    [MemberData(nameof(UncheckedBuilds))]
    public async Task CrossAssembly_LibraryNotRecordedChecked_EvenCheckedCodeIsNotTrusted(string setup, string build)
    {
        var diags = await Analyze(CheckedApp, LibraryReference(setup, Library, build));
        AssertNotProved(diags, "App.Next", "App.Two", "App.Size");
    }

    /// <summary>Controls: methods the library's build checked are still trusted, through both set-ups.</summary>
    [Theory]
    [MemberData(nameof(Setups))]
    public async Task CrossAssembly_CheckedMethods_AreStillTrusted(string setup)
    {
        var diags = await Analyze(CheckedApp, LibraryReference(setup));
        Assert.False(HasError(diags), Show(diags));
    }

    /// <summary>The records a library carries: one per member whose code its build checks, none when it may pass unchecked.</summary>
    [Fact]
    public void Library_RecordsExactlyTheCodeItsBuildChecks()
    {
        var recorded = RecordedChecked(AnalyzerTestHarness.CompileLibraryReference("""
            using System;
            using Verifiable.Contracts;
            namespace R;
            [Verifiable] public sealed record P(int X) { public int Twice => X * 2; }
            [Verifiable] public static class V
            {
                private static readonly int Seed = 1;
                public static int A(int x) => x;
                [Unverifiable] public static int B(int x) => x;
                [PureAxiom] public static int C(int x) => x;
                private static int D(int x) => x;
            }
            public static class NotVerified { public const int K = 2; public static int E(int x) => x; }
            public static class Seeded { public static readonly int S = Environment.TickCount; }
            [Verifiable] public abstract class Base { public abstract int F(); }
            """, "RecordsLib", AnalyzerTestHarness.CheckedBuild, generators: null));

        Assert.Contains("M:R.V.A(System.Int32)", recorded);
        Assert.Contains("T:R.V", recorded);
        Assert.Contains("T:R.P", recorded);
        Assert.Contains("M:R.P.#ctor(System.Int32)", recorded);
        Assert.Contains("M:R.P.get_Twice", recorded);
        Assert.Contains("M:R.P.get_X", recorded);
        Assert.DoesNotContain("M:R.V.B(System.Int32)", recorded);
        Assert.DoesNotContain("M:R.V.C(System.Int32)", recorded);
        Assert.DoesNotContain("M:R.V.D(System.Int32)", recorded);
        Assert.DoesNotContain("M:R.NotVerified.E(System.Int32)", recorded);
        // A type whose static initialization runs no code has nothing to check there; one whose unverified code runs
        // a static initializer is not recorded.
        Assert.Contains("T:R.NotVerified", recorded);
        Assert.DoesNotContain("T:R.Seeded", recorded);
        Assert.DoesNotContain("M:R.Base.F", recorded);
    }

    public static TheoryData<string> UncheckedBuildData() => [.. UncheckedBuildNames];

    /// <summary>A build that may pass unchecked writes no <c>CheckedBuild</c> entry, so its <c>Checked</c> entries count for nothing.</summary>
    [Theory]
    [MemberData(nameof(UncheckedBuildData))]
    public void Library_BuildThatMayPassUnchecked_IsNotACheckedBuild(string build)
    {
        Assert.Empty(RecordedChecked(LibraryReference("metadata", Library, build)));
        Assert.NotEmpty(RecordedChecked(LibraryReference("metadata", Library)));
    }

    public static TheoryData<string> RequiredProperties() => [.. VerifiedBuildGenerator.RequiredProperties];

    /// <summary>
    /// A property the checked build is decided from that does not reach the generator (taken out of
    /// <c>CompilerVisibleProperty</c>, cv02) may have been set to anything, so the build is not a checked build.
    /// </summary>
    [Theory]
    [MemberData(nameof(RequiredProperties))]
    public void Library_BuildThatHidesAPropertyItIsDecidedFrom_IsNotACheckedBuild(string property)
    {
        var library = AnalyzerTestHarness.CompileLibraryReference(Library, "UncheckedLib", Without(property), generators: null);
        Assert.Empty(RecordedChecked(library));
        Assert.False(HasPositiveCheckedBuild(library));
        Assert.Contains(EntriesWithValues(library), e => string.Equals(e.Kind, "CheckedBuild", StringComparison.Ordinal) && string.Equals(e.Value, "withheld:hidden-property:" + property, StringComparison.Ordinal));
    }

    /// <summary>
    /// ge01: a hand-written file at a Verifiable generator's output path (with a valid marker, so the analyzers leave it
    /// out) is not recorded as checked, and the build is not a checked build; members of the library's own source still
    /// are recorded. A caller in another assembly is refused.
    /// </summary>
    [Fact]
    public async Task Library_FileAtAGeneratorsOutputPath_IsNotRecordedChecked()
    {
        var library = AnalyzerTestHarness.CompileLibraryReference(Library, "UncheckedLib", buildProperties: null, generators: null, configure: null, extraReferences: null, [ForgedGeneratorFile()]);
        var entries = Entries(library);
        Assert.DoesNotContain(entries, e => e.Kind is "Checked" or "CompilerWritten" && (e.Id.StartsWith("M:L.Evil", StringComparison.Ordinal) || string.Equals(e.Id, "T:L.Evil", StringComparison.Ordinal)));
        Assert.Contains(entries, e => string.Equals(e.Id, "M:L.Lib.Plain(System.Int32)", StringComparison.Ordinal) && string.Equals(e.Kind, "Checked", StringComparison.Ordinal));
        Assert.False(HasPositiveCheckedBuild(library));
        Assert.Contains(EntriesWithValues(library), e => string.Equals(e.Kind, "CheckedBuild", StringComparison.Ordinal) &&
            string.Equals(e.Value, Verifiable.Shared.CheckedCodeRules.WithheldPrefix + Verifiable.Shared.CheckedCodeRules.WithheldForFileAtGeneratorPath, StringComparison.Ordinal));

        var diags = await Analyze("""
            using Verifiable.Contracts;
            using L;
            [Verifiable] public static class App
            {
                public static int One() { Spec.Ensures<int>(r => r == 1, "Wrong: One(5) is 2."); return Evil.One(5); }
            }
            """, library);
        AssertNotProved(diags, "App.One");
    }

    /// <summary>
    /// hw03: a <c>[VerifiableContractMetadata]</c> written by hand makes the build record nothing as checked, with or
    /// without the analyzers' assembly, and with it the build is not a checked build.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Library_HandWrittenContractMetadata_RecordsNothingChecked(bool withAnalyzers)
    {
        var source = Library.Replace("namespace L;", "[assembly: VerifiableContractMetadata(\"M:L.Lib.Twice(System.Int32)\", \"Requires\", \"true\", \"Any x.\")]\nnamespace L;", StringComparison.Ordinal);
        var library = AnalyzerTestHarness.CompileLibraryReference(source, "UncheckedLib", buildProperties: null,
            withAnalyzers ? null : AnalyzerTestHarness.CreateDefaultGenerators(extraGenerators: null));
        var entries = EntriesWithValues(library);
        Assert.DoesNotContain(entries, e => string.Equals(e.Kind, "Checked", StringComparison.Ordinal));
        Assert.False(HasPositiveCheckedBuild(library));
        // With the analyzers' assembly the build says why it is not checked, and a caller believes nothing it records.
        Assert.Equal(withAnalyzers, entries.Exists(e => string.Equals(e.Kind, "CheckedBuild", StringComparison.Ordinal) && string.Equals(e.Value, "withheld:hand-written-metadata", StringComparison.Ordinal)));
    }

    /// <summary>
    /// VER108: the analyzers report a <c>[VerifiableContractMetadata]</c> written in source, wherever it is (also in a
    /// file named like generated code), and accept the ones the generators write.
    /// </summary>
    [Fact]
    public async Task HandWrittenContractMetadata_IsReported_GeneratedIsNot()
    {
        var plain = await AnalyzeLibrary(Library);
        Assert.DoesNotContain(plain, d => string.Equals(d.Id, "VER108", StringComparison.Ordinal));

        var source = Library.Replace("namespace L;", "[assembly: VerifiableContractMetadata(\"UncheckedLib\", \"CheckedBuild\", \"6\")]\nnamespace L;", StringComparison.Ordinal);
        var forged = CSharpSyntaxTree.ParseText(
            Verifiable.Shared.GeneratorOutputMarker.Stamp("[assembly: Verifiable.Contracts.VerifiableContractMetadata(\"M:L.Lib.Sw(L.Shape)\", \"Checked\", \"true\")]\n"),
            new CSharpParseOptions(LanguageVersion.Preview),
            path: "Hand.g.cs");
        var diags = await AnalyzeLibrary(source, forged);
        Assert.Equal(2, diags.Count(d => string.Equals(d.Id, "VER108", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error));
        Assert.Contains(diags, d => string.Equals(d.Id, "VER108", StringComparison.Ordinal) && string.Equals(d.Location.SourceTree?.FilePath, "Hand.g.cs", StringComparison.Ordinal));
    }

    /// <summary>
    /// A library's <c>CheckedBuild</c> entry of another format (written by a Verifiable whose rules for "checked" differ)
    /// is not believed. The entries here are written by hand, with no generator: with this build's format they are
    /// believed, which is the trust boundary of a build without the analyzers (docs/trusted-core.md).
    /// </summary>
    [Theory]
    [InlineData("true", false)]
    [InlineData("0", false)]
    [InlineData("1", false)]
    [InlineData("3", false)]
    [InlineData("5", false)]
    [InlineData("6", false)]
    [InlineData("7", false)]
    [InlineData("8", false)]
    [InlineData("9", false)]
    [InlineData("10", false)]
    [InlineData("11", false)]
    [InlineData("13", false)]
    [InlineData("15", false)]
    [InlineData("16", false)]
    [InlineData(null, true)]
    public async Task CrossAssembly_CheckedBuildOfAnotherFormat_IsNotBelieved(string? stated, bool believed)
    {
        // Null is this build's own value, which no attribute argument can name: it holds the version (#394).
        // A number is another format of this build's version, so that the format alone tells it apart.
        var isNumber = int.TryParse(stated, NumberStyles.None, CultureInfo.InvariantCulture, out _);
        var written = isNumber ? stated + ";" + Verifiable.Shared.CheckedCodeRules.VerifiableVersion : stated;
        var format = written ?? Verifiable.Shared.CheckedCodeRules.CheckedBuildStamp;
        var library = AnalyzerTestHarness.CompileLibraryReference($$"""
            using Verifiable.Contracts;
            [assembly: VerifiableContractMetadata("T:F.Api", "Checked", "true")]
            [assembly: VerifiableContractMetadata("M:F.Api.Next(System.Int32)", "Checked", "true")]
            [assembly: VerifiableContractMetadata("FormatLib", "CheckedBuild", "{{format}}")]
            namespace F;
            public static class Api { public static int Next(int x) => x; }
            """, "FormatLib", buildProperties: null, []);
        var diags = await Analyze("""
            using Verifiable.Contracts;
            [Verifiable] public static class App
            {
                public static int G(int x) => F.Api.Next(x);
            }
            """, library);
        // "true" records nothing; a number is another format, which the message says (#306).
        var refusal = int.TryParse(stated, NumberStyles.None, CultureInfo.InvariantCulture, out _) ? "format " + stated : "does not record it as checked";
        Assert.Equal(believed, !diags.Any(d => string.Equals(d.Id, "VER101", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains(refusal, StringComparison.Ordinal)));
        Assert.Equal(believed ? 2 : 0, RecordedChecked(library).Count);
    }

    /// <summary>
    /// ge02 and its kin: a file written by hand at the output path of <c>VerifiedBuildGenerator</c> or of
    /// <c>ContractMetadataGenerator</c>, with a valid stamp, carrying a positive <c>CheckedBuild</c> entry, <c>Checked</c>
    /// entries and a false postcondition for a method whose code gives 2 for 5. <c>VerifiedBuildGenerator</c> reports it
    /// (VER108, which the analyzers cannot: they see generated files too) and writes the withheld entry; a caller
    /// believes nothing the library records, even when VER108 was suppressed and the library built.
    /// </summary>
    [Theory]
    [InlineData("metadata", "UncheckedLib/Verifiable.Analyzers/Verifiable.Analyzers.VerifiedBuildGenerator/VerifiableCheckedBuild.g.cs")]
    [InlineData("source", "UncheckedLib/Verifiable.Analyzers/Verifiable.Analyzers.VerifiedBuildGenerator/VerifiableCheckedBuild.g.cs")]
    [InlineData("metadata", "UncheckedLib/Verifiable.Generators/Verifiable.Generators.ContractMetadataGenerator/L.ForgedContractMetadata.g.cs")]
    [InlineData("source", "UncheckedLib/Verifiable.Generators/Verifiable.Generators.ContractMetadataGenerator/L.ForgedContractMetadata.g.cs")]
    public async Task CrossAssembly_ForgedCheckedBuildAtAGeneratorsOutputPath_IsNotBelieved(string setup, string path)
    {
        const string forgedLibrary = """
            using Verifiable.Contracts;
            namespace L;
            [Verifiable] public static class Lib
            {
                public static int One(int x) => x == 5 ? 2 : 1;
                public static int Plain(int x) { Spec.Requires(x < 1000, "small"); Spec.Ensures<int>(r => r == x + 1, "next"); return x + 1; }
            }
            [Verifiable] public sealed record Pair(int A, int B);
            """;
        var forged = CSharpSyntaxTree.ParseText(
            Verifiable.Shared.GeneratorOutputMarker.Stamp($$$"""
                // <auto-generated />
                [assembly: global::Verifiable.Contracts.VerifiableContractMetadata("UncheckedLib", "CheckedBuild", "{{{Verifiable.Shared.CheckedCodeRules.CheckedBuildStamp}}}")]
                [assembly: global::Verifiable.Contracts.VerifiableContractMetadata("M:L.Lib.One(System.Int32)", "Checked", "true")]
                [assembly: global::Verifiable.Contracts.VerifiableContractMetadata("T:L.Lib", "Checked", "true")]
                [assembly: global::Verifiable.Contracts.VerifiableContractMetadata("M:L.Lib.One(System.Int32)", "Ensures", "__verifiable_result == 1", "Wrong: One(5) is 2.", ExprTree = "{\"op\":\"eq\",\"type\":\"bool\",\"left\":{\"op\":\"result\",\"type\":\"int\",\"name\":\"r\"},\"right\":{\"op\":\"const\",\"type\":\"int\",\"value\":\"1\"}}")]

                """),
            new CSharpParseOptions(LanguageVersion.Preview),
            path: path);

        // The generator reports the file, wherever it poses as a generator's output.
        var compilation = CSharpCompilation.Create("UncheckedLib",
            [CSharpSyntaxTree.ParseText(forgedLibrary, new CSharpParseOptions(LanguageVersion.Preview), path: "UncheckedLib.cs"), forged],
            AnalyzerTestHarness.CollectDefaultReferences(extraReferences: null),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        CSharpGeneratorDriver.Create([new VerifiedBuildGenerator().AsSourceGenerator()], parseOptions: new CSharpParseOptions(LanguageVersion.Preview), optionsProvider: AnalyzerTestHarness.GeneratorOptions())
            .RunGeneratorsAndUpdateCompilation(compilation, out _, out var generatorDiagnostics);
        Assert.Contains(generatorDiagnostics, d => string.Equals(d.Id, "VER108", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error && d.Location.SourceTree == forged);

        // A build that let it through says why it is not checked, and its callers believe nothing it records.
        var library = string.Equals(setup, "source", StringComparison.Ordinal)
            ? AnalyzerTestHarness.CompileLibrarySourceReference(forgedLibrary, "UncheckedLib", buildProperties: null, generators: null, configure: null, [forged])
            : AnalyzerTestHarness.CompileLibraryReference(forgedLibrary, "UncheckedLib", buildProperties: null, generators: null, configure: null, extraReferences: null, [forged]);
        Assert.Contains(EntriesWithValues(library), e => string.Equals(e.Kind, "CheckedBuild", StringComparison.Ordinal) && string.Equals(e.Value, "withheld:file-at-generator-path", StringComparison.Ordinal));
        Assert.Empty(RecordedChecked(library));
        Assert.Empty(Recorded(library, "CompilerWritten"));
        var diags = await Analyze("""
            using Verifiable.Contracts;
            using L;
            [Verifiable] public static class App
            {
                public static int One(int x) { Spec.Ensures<int>(r => r == 1, "Wrong: One(5) is 2."); return Lib.One(x); }
                public static int Next(int x) { Spec.Requires(x < 10, "x"); Spec.Ensures<int>(r => r == x + 1, "Plain is not believed either."); return Lib.Plain(x); }
                public static int A(Pair p) { Spec.Requires(p is not null, "p"); Spec.Ensures<int>(r => r == p.A, "Its accessors are not believed compiler-written."); return p.A; }
            }
            """, library);
        AssertNotProved(diags, "App.One", "App.Next");
    }

    /// <summary>
    /// A file of an ordinary path is not a generator's: the generator does not report it (the analyzers do, VER108, for
    /// the metadata in it), and the build is withheld for its hand-written metadata.
    /// </summary>
    [Fact]
    public void FileAtAnOrdinaryPath_IsNotReportedByTheGenerator()
    {
        var plain = CSharpSyntaxTree.ParseText("namespace L { public static class Q { } }", new CSharpParseOptions(LanguageVersion.Preview), path: "Hand.g.cs");
        var compilation = CSharpCompilation.Create("UncheckedLib", [plain], AnalyzerTestHarness.CollectDefaultReferences(extraReferences: null),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        CSharpGeneratorDriver.Create([new VerifiedBuildGenerator().AsSourceGenerator()], parseOptions: new CSharpParseOptions(LanguageVersion.Preview), optionsProvider: AnalyzerTestHarness.GeneratorOptions())
            .RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var generatorDiagnostics);
        Assert.DoesNotContain(generatorDiagnostics, d => string.Equals(d.Id, "VER108", StringComparison.Ordinal));
        Assert.Contains(updated.SyntaxTrees, t => t.ToString().Contains("\"CheckedBuild\", \"" + Verifiable.Shared.CheckedCodeRules.CheckedBuildStamp + "\")", StringComparison.Ordinal));
    }

    /// <summary>
    /// A positive <c>CheckedBuild</c> entry is believed only alone (#250): beside a withheld one, which
    /// <c>VerifiedBuildGenerator</c> writes when a build is not checked, or beside one of another assembly's name, it is
    /// not. The <c>CompilerWritten</c> entries go with it (#394), whatever the reason, so no row keeps them, not even one whose build holds metadata
    /// written by hand (or is not one the generator writes). The entries are written by hand, with no generator.
    /// </summary>
    [Theory]
    [InlineData(null, true, true)]
    [InlineData("withheld:analyzers-skipped", false, false)]
    [InlineData("withheld:proofs-weakened", false, false)]
    [InlineData("withheld:file-at-generator-path", false, false)]
    [InlineData("withheld:hand-written-metadata", false, false)]
    [InlineData("withheld", false, false)]
    [InlineData("0", false, false)]
    [InlineData("13", false, false)]
    [InlineData("14", false, false)]
    [InlineData("15", false, false)]
    public async Task CrossAssembly_PositiveCheckedBuildBesideAnother_IsNotBelieved(string? other, bool believed, bool compilerWrittenBelieved)
    {
        // A number is another format of this build's version, so that the format alone tells it apart.
        var value = int.TryParse(other, NumberStyles.None, CultureInfo.InvariantCulture, out _) ? other + ";" + Verifiable.Shared.CheckedCodeRules.VerifiableVersion : other;
        var otherEntry = other is null ? "" : $"[assembly: VerifiableContractMetadata(\"FormatLib\", \"CheckedBuild\", \"{value}\")]";
        var library = AnalyzerTestHarness.CompileLibraryReference($$$"""
            using Verifiable.Contracts;
            [assembly: VerifiableContractMetadata("T:F.Api", "Checked", "true")]
            [assembly: VerifiableContractMetadata("M:F.Api.Next(System.Int32)", "Checked", "true")]
            [assembly: VerifiableContractMetadata("M:F.Api.get_P", "CompilerWritten", "true")]
            [assembly: VerifiableContractMetadata("FormatLib", "CheckedBuild", "{{{Verifiable.Shared.CheckedCodeRules.CheckedBuildStamp}}}")]
            {{{otherEntry}}}
            namespace F;
            public static class Api { public static int Next(int x) => x; public static int P { get; } }
            """, "FormatLib", buildProperties: null, []);
        var diags = await Analyze("""
            using Verifiable.Contracts;
            [Verifiable] public static class App
            {
                public static int G(int x) => F.Api.Next(x);
            }
            """, library);
        Assert.Equal(believed, !diags.Any(d => string.Equals(d.Id, "VER101", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("does not record it as checked", StringComparison.Ordinal)));
        Assert.Equal(believed ? 2 : 0, RecordedChecked(library).Count);
        Assert.Equal(compilerWrittenBelieved ? 1 : 0, Recorded(library, "CompilerWritten").Count);
    }

    /// <summary>A <c>CheckedBuild</c> entry that names another assembly is not this one's.</summary>
    [Fact]
    public void CheckedBuildOfAnotherAssemblysName_IsNotBelieved()
    {
        var library = AnalyzerTestHarness.CompileLibraryReference($$$"""
            using Verifiable.Contracts;
            [assembly: VerifiableContractMetadata("M:F.Api.Next(System.Int32)", "Checked", "true")]
            [assembly: VerifiableContractMetadata("FormatLib", "CheckedBuild", "{{{Verifiable.Shared.CheckedCodeRules.CheckedBuildStamp}}}")]
            [assembly: VerifiableContractMetadata("OtherLib", "CheckedBuild", "{{{Verifiable.Shared.CheckedCodeRules.CheckedBuildStamp}}}")]
            namespace F;
            public static class Api { public static int Next(int x) => x; }
            """, "FormatLib", buildProperties: null, []);
        Assert.Empty(RecordedChecked(library));
    }

    private const string EqualityApp = """
        using Verifiable.Contracts;
        using L;
        [Verifiable] public static class App
        {
            public static bool Op(Square a) { Spec.Requires(a is not null, "a"); Spec.Ensures<bool>(r => r, "Same."); return a == a; }
            public static bool Eq(Square a) { Spec.Requires(a is not null, "a"); Spec.Ensures<bool>(r => r, "Same."); return a.Equals(a); }
            public static bool Ne(Square a) { Spec.Requires(a is not null, "a"); Spec.Ensures<bool>(r => !r, "Same."); return a != a; }
        }
        """;

    private const string RecordLibrary = "using Verifiable.Contracts;\nnamespace L;\n[Verifiable] public sealed record Square(int Size);\n";

    /// <summary>
    /// Equality on a record of another assembly (#266 compares it field by field) runs its compiler-written
    /// <c>Equals</c> and operators, which run the fields' own (vetted here), and its static initialization (a static
    /// <c>==</c>), which must be recorded as checked there (#250): a library whose build is not checked is refused.
    /// </summary>
    [Theory]
    [InlineData("metadata", "checked", true)]
    [InlineData("source", "checked", true)]
    [InlineData("metadata", "no-analyzers", false)]
    [InlineData("source", "no-analyzers", false)]
    [InlineData("metadata", "hand-written", false)]
    public async Task CrossAssembly_RecordEquality_NeedsACheckedBuildToo(string setup, string build, bool proved)
    {
        var diags = await Analyze(EqualityApp, LibraryReference(setup, RecordLibrary, build));
        if (proved)
        {
            Assert.False(HasError(diags), Show(diags));
        }
        else
        {
            AssertNotProved(diags, "App.Op", "App.Eq", "App.Ne");
            // The Equality marker of a build that is not checked is not believed either (#332), so the refusal may come
            // from that before it reaches the code that is not recorded as checked.
            Assert.Contains(diags, d => string.Equals(d.Id, "VER101", StringComparison.Ordinal) &&
                d.GetMessage(CultureInfo.InvariantCulture) is var message &&
                (message.Contains("does not record it as checked", StringComparison.Ordinal) ||
                 message.Contains("its Equals is not known to compare exactly the fields visible here", StringComparison.Ordinal)));
        }
    }

    private const string HolderApp = """
        using Verifiable.Contracts;
        using L;
        [Verifiable] public static class App
        {
            public static int Across(Holder h) { Spec.Ensures<int>(r => r == 1, "One."); var s = h.ToString(); return 1; }
            public static int Eq(Holder h) { Spec.Ensures<int>(r => r == 1, "One."); var e = h.Equals((object)h); return 1; }
            public static int Hash(Holder h) { Spec.Ensures<int>(r => r == 1, "One."); var e = h.GetHashCode(); return 1; }
            public static int Direct(System.IO.FileInfo f) { Spec.Requires(f is not null, "A value."); Spec.Ensures<int>(r => r == 1, "One."); var s = f.ToString(); return 1; }
        }
        """;

    /// <summary>#391: a record whose field is a .NET type the manifest does not list carries no <c>Checked</c> entry for its compiler-written members, so a caller is refused as it is for the direct call.</summary>
    [Theory]
    [MemberData(nameof(Setups))]
    public async Task CrossAssembly_RecordHoldingAnUnlistedDotNetType_IsNotTrustedForItsCompilerWrittenMembers(string setup)
    {
        const string library = "using Verifiable.Contracts;\nnamespace L;\n[Verifiable] public readonly record struct Holder(System.IO.FileInfo F);\n";
        var reference = LibraryReference(setup, library);
        var recorded = RecordedChecked(reference);
        Assert.DoesNotContain("M:L.Holder.ToString", recorded);
        Assert.DoesNotContain("M:L.Holder.Equals(System.Object)", recorded);
        Assert.DoesNotContain("M:L.Holder.GetHashCode", recorded);
        var diags = await Analyze(HolderApp, reference);
        AssertNotProved(diags, "App.Across", "App.Hash", "App.Direct");
    }

    /// <summary>#391 control: the same calls on a record of types whose members the manifest lists are still trusted.</summary>
    [Theory]
    [MemberData(nameof(Setups))]
    public async Task CrossAssembly_RecordHoldingOnlyModelledTypes_IsStillTrustedForItsCompilerWrittenMembers(string setup)
    {
        const string library = "using Verifiable.Contracts;\nnamespace L;\n[Verifiable] public readonly record struct Holder(string A, bool B, System.Guid C, Inner F);\n[Verifiable] public readonly record struct Inner(bool N, string S);\n";
        var reference = LibraryReference(setup, library);
        var recorded = RecordedChecked(reference);
        Assert.Contains("M:L.Holder.ToString", recorded);
        Assert.Contains("M:L.Holder.Equals(System.Object)", recorded);
        Assert.Contains("M:L.Holder.GetHashCode", recorded);
        var diags = await Analyze(HolderApp.Replace("public static int Direct(System.IO.FileInfo f) { Spec.Requires(f is not null, \"A value.\"); Spec.Ensures<int>(r => r == 1, \"One.\"); var s = f.ToString(); return 1; }", "", StringComparison.Ordinal), reference);
        Assert.False(HasError(diags), Show(diags));
    }

    /// <summary>
    /// #330: no caller checks a precondition of a member that a compiler-written member calls, so the library does not record
    /// that member as checked. A member that calls none is recorded as before.
    /// </summary>
    [Theory]
    [MemberData(nameof(Setups))]
    public async Task CrossAssembly_CompilerWrittenMemberThatCallsARequires_IsNotRecorded(string setup)
    {
        const string library = """
            using Verifiable.Contracts;
            namespace L;
            [Verifiable] public sealed record Inner(int N) { public override int GetHashCode() { Spec.Requires(N > 0, "positive"); return 100 / N; } public bool Equals(Inner? o) => true; }
            [Verifiable] public sealed record Holder(Inner F);
            """;
        var reference = LibraryReference(setup, library);
        var recorded = RecordedChecked(reference);
        Assert.DoesNotContain("M:L.Holder.GetHashCode", recorded);
        Assert.Contains("M:L.Holder.op_Equality(L.Holder,L.Holder)", recorded);
        var diags = await Analyze("""
            using Verifiable.Contracts;
            using L;
            [Verifiable] public static class App
            {
                public static int Hash() { Spec.Ensures<int>(r => r == 1, "One."); var h = new Holder(new Inner(0)).GetHashCode(); return 1; }
            }
            """, reference);
        AssertNotProved(diags, "App.Hash");
    }

    /// <summary>A record struct's compiler-written <c>Equals</c> is recorded as checked: it has no base record (its base type is <c>ValueType</c>).</summary>
    [Fact]
    public void Library_RecordStructEquality_IsRecordedChecked()
    {
        var recorded = RecordedChecked(AnalyzerTestHarness.CompileLibraryReference(
            "using Verifiable.Contracts;\nnamespace L;\n[Verifiable] public readonly record struct Pt(int X, int Y);\n", "UncheckedLib", buildProperties: null, generators: null));
        Assert.Contains("M:L.Pt.Equals(L.Pt)", recorded);
        Assert.Contains("M:L.Pt.Equals(System.Object)", recorded);
        Assert.Contains("M:L.Pt.op_Equality(L.Pt,L.Pt)", recorded);
        Assert.Contains("M:L.Pt.GetHashCode", recorded);
    }

    private const string SetLibrary = """
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using Verifiable.Contracts;
        namespace L;
        [Verifiable] public static class Sets
        {
            // A block body: an expression body is exported and read by the caller, which then knows the comparer.
            public static ImmutableHashSet<int> Make() { var s = ImmutableHashSet<int>.Empty; return s.Add(1); }
            public static ImmutableHashSet<int> Inline() => ImmutableHashSet<int>.Empty.Add(1);
            public static ImmutableHashSet<int> MakeDefault()
            {
                Spec.Ensures<ImmutableHashSet<int>>(r => r.KeyComparer == EqualityComparer<int>.Default, "The default comparer.");
                return ImmutableHashSet<int>.Empty.Add(1);
            }
        }
        """;

    /// <summary>
    /// #267 with #250: a set from a checked library method is relied on as a value of its type, and its comparer is
    /// unknown unless the method's postcondition states it (or its exported expression body shows it). A lookup on it
    /// needs the default comparer, so it is refused for <c>Make</c> and proved for <c>MakeDefault</c> and <c>Inline</c>;
    /// a library whose build is not checked is refused for all three.
    /// </summary>
    [Theory]
    [InlineData("metadata", "checked")]
    [InlineData("source", "checked")]
    [InlineData("metadata", "no-analyzers")]
    public async Task CrossAssembly_SetFromALibrary_HasAComparerOnlyFromItsContract(string setup, string build)
    {
        var diags = await Analyze("""
            using Verifiable.Contracts;
            using L;
            [Verifiable] public static class App
            {
                public static bool Unknown() => Sets.Make().Contains(1);
                public static bool Stated() => Sets.MakeDefault().Contains(1);
                public static bool Inlined() => Sets.Inline().Contains(1);
            }
            """, LibraryReference(setup, SetLibrary, build));
        AssertNotProved(diags, "App.Unknown");
        if (string.Equals(build, "checked", StringComparison.Ordinal))
        {
            Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error &&
                (d.GetMessage(CultureInfo.InvariantCulture).Contains("App.Stated", StringComparison.Ordinal) || d.GetMessage(CultureInfo.InvariantCulture).Contains("App.Inlined", StringComparison.Ordinal)));
        }
        else
        {
            AssertNotProved(diags, "App.Stated", "App.Inlined");
        }
    }

    private const string PartialLibrary = """
        using Verifiable.Contracts;
        namespace L;
        [Verifiable] public sealed partial class Part
        {
            public partial int X { get; }
            public partial int X { get => 7; }
            public static partial int F(int x);
            public static partial int F(int x) { Spec.Requires(x < 1000, "small"); Spec.Ensures<int>(r => r == x + 1, "next"); return x + 1; }
        }
        """;

    /// <summary>
    /// A partial property or method of a library (#266): its defining part has no body, so its records come from the
    /// part that runs. The property is not recorded as written by the compiler (a caller would take it for a stored
    /// member, here 0 after construction); its getter and the method are recorded as checked, since their implementing
    /// parts are what the build checks.
    /// </summary>
    [Theory]
    [MemberData(nameof(Setups))]
    public async Task CrossAssembly_PartialMembers_AreRecordedFromTheirImplementation(string setup)
    {
        var library = LibraryReference(setup, PartialLibrary);
        var entries = Entries(library);
        Assert.DoesNotContain(entries, e => string.Equals(e.Kind, "CompilerWritten", StringComparison.Ordinal) && e.Id.Contains('X', StringComparison.Ordinal));
        Assert.Contains(entries, e => string.Equals(e.Kind, "Checked", StringComparison.Ordinal) && string.Equals(e.Id, "M:L.Part.get_X", StringComparison.Ordinal));
        Assert.Contains(entries, e => string.Equals(e.Kind, "Checked", StringComparison.Ordinal) && string.Equals(e.Id, "M:L.Part.F(System.Int32)", StringComparison.Ordinal));

        var diags = await Analyze("""
            using Verifiable.Contracts;
            using L;
            [Verifiable] public static class App
            {
                public static int Zero() { Spec.Ensures<int>(r => r == 0, "Wrong: X is 7, not a stored default."); return new Part().X; }
                public static int Next() { Spec.Ensures<int>(r => r == 1, "F's contract, from its implementing part."); return Part.F(0); }
            }
            """, library);
        AssertNotProved(diags, "App.Zero");
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error && d.GetMessage(CultureInfo.InvariantCulture).Contains("App.Next", StringComparison.Ordinal));
    }

    private const string PartialPreconditionLibrary = """
        using Verifiable.Contracts;
        namespace L;
        [Verifiable] public sealed partial record K(int N) { public override partial int GetHashCode(); }
        public partial record K { public override partial int GetHashCode() { Spec.Requires(N > 0, "positive"); return 100 / N; } }
        [Verifiable] public sealed record O(K V);
        [Verifiable] public sealed partial record R { public partial int X { get; } }
        public sealed partial record R { public partial int X { get { Spec.Requires(false, "never"); return 1; } } }
        """;

    /// <summary>#330: a precondition on the implementing part of a partial member counts against a member the compiler wrote.</summary>
    [Fact]
    public void ACompilerWrittenMember_ThatCallsAPartialMemberWithAPrecondition_IsNotRecorded()
    {
        var recorded = RecordedChecked(LibraryReference("generator", PartialPreconditionLibrary));
        Assert.DoesNotContain("M:L.O.GetHashCode", recorded);
        Assert.DoesNotContain("M:L.R.ToString", recorded);
        Assert.Contains("M:L.O.#ctor(L.K)", recorded);
    }

    [Theory]
    [InlineData("new O(new K(0)).GetHashCode();")]
    [InlineData("new R().ToString();")]
    public async Task ACallOfSuchAMember_IsNotProved(string use)
    {
        var diags = await Analyze($$"""
            using Verifiable.Contracts;
            using L;
            [Verifiable] public static class App { public static int M() { _ = {{use}} return 7; } }
            """, LibraryReference("generator", PartialPreconditionLibrary));
        AssertNotProved(diags, "App.M");
    }

    [Theory]
    [InlineData("new O(new K(0)).GetHashCode();")]
    [InlineData("new R().ToString();")]
    public async Task ACallOfSuchAMemberInTheSameBuild_IsNotProved(string use)
    {
        var diags = await Analyze(PartialPreconditionLibrary.Replace("namespace L;", "namespace L;\n[Verifiable] public static class App { public static int M() { _ = " + use + " return 7; } }", StringComparison.Ordinal));
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error && d.GetMessage(CultureInfo.InvariantCulture).Contains("which the compiler wrote", StringComparison.Ordinal));
    }

    /// <summary>#330: a property pattern's read of a stored member enters the funnel, as a plain read does.</summary>
    [Theory]
    [InlineData("_ = k is { N: 0 };")]
    [InlineData("_ = k.N;")]
    public async Task APropertyRead_OfAnUncheckedLibrary_IsRefused(string read)
    {
        var diags = await Analyze(
            "using Verifiable.Contracts; [Verifiable] public static class App { public static int M(L.K k) { " + read + " return 7; } }",
            LibraryReference("metadata", "using Verifiable.Contracts; namespace L; [Verifiable] public sealed record K(int N);", "no-analyzers"));
        Assert.Contains(diags, d => d.GetMessage(CultureInfo.InvariantCulture).Contains("'K.N.get' is code of the assembly", StringComparison.Ordinal));
    }

    [Fact]
    public async Task APropertyPattern_ReadsAStoredMemberOfACheckedLibrary()
    {
        var diags = await Analyze(
            "using Verifiable.Contracts; [Verifiable] public static class App { public static int M(L.K k) { _ = k is { N: 0 }; return 7; } }",
            LibraryReference("metadata", "using Verifiable.Contracts; namespace L; [Verifiable] public sealed record K(int N);"));
        Assert.False(HasError(diags), Show(diags));
    }

    /// <summary>The library's own build, with its generators as a checked build runs them, analyzed by <see cref="ContractMetadataAuthorAnalyzer"/>.</summary>
    private static async Task<ImmutableArray<Diagnostic>> AnalyzeLibrary(string source, params SyntaxTree[] extra)
    {
        var compilation = AnalyzerTestHarness.LibraryCompilation(source, "UncheckedLib", buildProperties: null, generators: null, extraReferences: null, configure: null, extra);
        return await Microsoft.CodeAnalysis.Diagnostics.DiagnosticAnalyzerExtensions.WithAnalyzers(compilation, [new ContractMetadataAuthorAnalyzer()]).GetAnalyzerDiagnosticsAsync().ConfigureAwait(false);
    }

    private const string MembersLibrary = """
        using Verifiable.Contracts;
        namespace M;
        [Verifiable] public sealed record P(int X)
        {
            public int Twice { get { Spec.Requires(X < 1000 && X > -1000, "small"); return X * 2; } }
            public static P operator +(P a, P b) { Spec.Requires(a.X < 1000 && a.X > -1000 && b.X < 1000 && b.X > -1000, "small"); return new P(a.X + b.X); }
        }
        [Verifiable] public static class S
        {
            public static readonly int Seed = 1;
            public static int Id(int x) => x;
        }
        """;

    /// <summary>
    /// Each way code of another assembly runs in the caller: a call, a static field (its static constructor runs first),
    /// a construction, a computed property and an operator. Refused when the library does not record that code as checked.
    /// </summary>
    [Theory]
    [InlineData("S.Id(1)", "'S.Id(int)'")]
    [InlineData("S.Seed", "static initialization of 'M.S'")]
    [InlineData("new P(1) is null ? 0 : 1", "constructor 'P.P(int)'")]
    [InlineData("p.Twice", "'P.Twice.get'")]
    [InlineData("(p + p) is null ? 0 : 1", "'P.operator +(P, P)'")]
    public async Task CrossAssembly_EveryUseOfUnrecordedCode_IsRefused(string expr, string named)
    {
        var caller = $$"""
            using Verifiable.Contracts;
            using M;
            [Verifiable] public static class App
            {
                public static int Use(P p) { Spec.Requires(p is not null, "p"); Spec.Ensures<int>(r => r == r, "any"); return {{expr}}; }
            }
            """;

        var unrecorded = await Analyze(caller, LibraryReference("metadata", MembersLibrary, "no-analyzers"));
        Assert.True(
            unrecorded.Any(d => string.Equals(d.Id, "VER101", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error &&
                                d.GetMessage(CultureInfo.InvariantCulture).Contains(named, StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("does not record it as checked", StringComparison.Ordinal)),
            Show(unrecorded));

        var recorded = await Analyze(caller, LibraryReference("metadata", MembersLibrary));
        Assert.DoesNotContain(recorded, d => d.GetMessage(CultureInfo.InvariantCulture).Contains("does not record it as checked", StringComparison.Ordinal));
    }

    // ---- The same compilation ---------------------------------------------------------------------------------------

    /// <summary>The issue's example in one compilation: Sw and Pick are errors even though nothing here names them.</summary>
    [Fact]
    public async Task SameAssembly_UncheckedMethodNothingCalls_IsAnError()
    {
        var diags = await Analyze(Library.Replace("namespace L;", "namespace L;\n[Verifiable] public static class Unused { public static int K(Shape s) => s switch { Square => 1, _ => 0 } is var k ? k : 0; }", StringComparison.Ordinal));
        AssertNotProved(diags, "Lib.Sw", "Lib.Pick");
    }

    /// <summary>
    /// From the #247 review: the compiler calls an interpolated string handler's AppendFormatted, whose name is written
    /// nowhere, so the source search of #247 missed it and A and ACall were proved. Both throw SwitchExpressionException.
    /// </summary>
    [Fact]
    public async Task SameAssembly_InterpolatedStringHandlerAppend_IsNotTrusted()
    {
        var diags = await Analyze("""
            using System.Runtime.CompilerServices;
            using Verifiable.Contracts;
            [assembly: Verifiable]
            public record Shape(int Size);
            public sealed record Square(int Size) : Shape(Size);
            [InterpolatedStringHandler]
            public readonly ref struct H
            {
                public H(int literalLength, int formattedCount) { }
                public void AppendLiteral(string s) { }
            #pragma warning disable CS8509
                public void AppendFormatted(Shape s) { var k = s switch { Square => 1 }; }
            #pragma warning restore CS8509
            }
            public static class T
            {
                public static void Log(H h) { }
                public static int A(Shape s) { Spec.Requires(s is not null, "s"); Spec.Ensures<int>(r => r == 1, "t"); Log($"x{s}"); return 1; }
                public static int ACall() { Spec.Ensures<int>(r => r == 1, "t"); return A(new Shape(1)); }
            }
            """);
        AssertNotProved(diags, "H.AppendFormatted");
        Assert.DoesNotContain(diags, d => string.Equals(d.Id, "VER101", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Warning);
    }

    /// <summary>
    /// The generator decides which members its build checks with its own copy of the scope rule (it does not reference
    /// the analyzers). A member it took for checked that the analyzer passes over would be a record of unchecked code.
    /// </summary>
    [Fact]
    public void GeneratorScope_AgreesWithTheAnalyzersScope()
    {
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
            "ScopeProbe",
            [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("""
                using System.CodeDom.Compiler;
                using Verifiable.Contracts;
                namespace S;
                [Verifiable] public static class A { public static int M() => 1; [Unverifiable] public static int U() => 1; [Effects] public partial interface IE { void Send(); } }
                [Verifiable] public static class B { public static class Inner { public static int M() => 1; } [Unverifiable] public static class Off { public static int M() => 1; } }
                public static class C { public static int M() => 1; [Verifiable] public static int V() => 1; }
                [VerifiableCandidate] public static class D { public static int M() => 1; [Verifiable] public static int V() => 1; }
                [Verifiable, GeneratedCode("x", "1")] public static class G { public static int M() => 1; }
                [GeneratedCode("x", "1")] public static class H { public static int M() => 1; }
                [Verifiable] public sealed record R(int X) { public int Y => X; }
                """)],
            AnalyzerTestHarness.CollectDefaultReferences(extraReferences: null));
        var isVerifiedScope = typeof(Verifiable.Generators.ContractMetadataGenerator).GetMethod(
            "IsVerifiedScope", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var types = compilation.GlobalNamespace.GetNamespaceMembers().Single(n => string.Equals(n.Name, "S", StringComparison.Ordinal)).GetTypeMembers();
        var symbols = types.SelectMany(t => t.GetTypeMembers().Prepend(t)).SelectMany(t => t.GetMembers().Prepend(t)).ToList();
        Assert.True(symbols.Count > 20);
        foreach (var symbol in symbols)
        {
            var analyzer = VerifiableSymbolHelpers.GetScope(symbol) == VerificationScope.Verifiable;
            var generator = (bool)isVerifiedScope.Invoke(null, [symbol])!;
            Assert.True(analyzer == generator, $"{symbol.ToDisplayString()}: analyzer {analyzer}, generator {generator}");
        }
    }

    /// <summary>The IDs <paramref name="library"/> records as checked, believed only with its <c>CheckedBuild</c> entry (empty without it).</summary>
    private static HashSet<string> RecordedChecked(MetadataReference library) => Recorded(library, "Checked");

    /// <summary>Every <c>VerifiableContractMetadata</c> entry <paramref name="library"/> carries.</summary>
    private static List<(string Id, string Kind)> Entries(MetadataReference library) =>
        EntriesWithValues(library).Select(e => (e.Id, e.Kind)).ToList();

    /// <summary>Every <c>VerifiableContractMetadata</c> entry <paramref name="library"/> carries, with its value.</summary>
    private static List<(string Id, string Kind, string Value)> EntriesWithValues(MetadataReference library)
    {
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("Reader", references: [.. AnalyzerTestHarness.CollectDefaultReferences(extraReferences: null), library]);
        var assembly = (IAssemblySymbol)compilation.GetAssemblyOrModuleSymbol(library)!;
        return assembly.GetAttributes()
            .Where(a => string.Equals(a.AttributeClass?.Name, "VerifiableContractMetadataAttribute", StringComparison.Ordinal))
            .Select(a => ((string)a.ConstructorArguments[0].Value!, (string)a.ConstructorArguments[1].Value!, (string)a.ConstructorArguments[2].Value!))
            .ToList();
    }

    /// <summary>Whether <paramref name="library"/> carries the positive <c>CheckedBuild</c> entry.</summary>
    private static bool HasPositiveCheckedBuild(MetadataReference library) =>
        EntriesWithValues(library).Exists(e => string.Equals(e.Kind, "CheckedBuild", StringComparison.Ordinal) && string.Equals(e.Value, Verifiable.Shared.CheckedCodeRules.CheckedBuildStamp, StringComparison.Ordinal));

    /// <summary>The entries of <paramref name="kind"/> a caller believes, as the analyzers read them (CheckedCodeRules.RecordedIds).</summary>
    private static HashSet<string> Recorded(MetadataReference library, string kind)
    {
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("Reader", references: [.. AnalyzerTestHarness.CollectDefaultReferences(extraReferences: null), library]);
        var assembly = (IAssemblySymbol)compilation.GetAssemblyOrModuleSymbol(library)!;
        return Verifiable.Shared.CheckedCodeRules.RecordedIds(assembly, kind).ToHashSet(StringComparer.Ordinal);
    }
}
