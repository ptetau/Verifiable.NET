using System;
using System.Collections.Generic;
using System.Collections.Immutable;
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
        #pragma warning disable CS8509
            public static int Sw(Shape s) => s switch { Square => 1 };
        #pragma warning restore CS8509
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
        string.Join("\n", diags.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal) || d.Id == "AD0001")
            .Select(d => $"{d.Id} {d.Severity} L{d.Location.GetLineSpan().StartLinePosition.Line + 1}: {d.GetMessage().Split('\n')[0]}"));

    private static Task<ImmutableArray<Diagnostic>> Analyze(string source, params MetadataReference[] references) =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, references, null, null, Analyzers());

    private static Task<ImmutableArray<Diagnostic>> Analyze(string source, IReadOnlyDictionary<string, string> properties) =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, null, properties, null, Analyzers());

    private static bool HasError(ImmutableArray<Diagnostic> diags) =>
        diags.Any(d => d.Severity == DiagnosticSeverity.Error && d.Id != "VER104");

    /// <summary>Each of <paramref name="methods"/> has an error that names it.</summary>
    private static void AssertNotProved(ImmutableArray<Diagnostic> diags, params string[] methods)
    {
        foreach (var method in methods)
        {
            Assert.True(
                diags.Any(d => d.Severity == DiagnosticSeverity.Error && d.Id != "VER104" && d.GetMessage().Contains(method, StringComparison.Ordinal)),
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
            Assert.True(diags.Any(d => d.Id == "VER101" && d.Severity == DiagnosticSeverity.Error && d.GetMessage().Contains(name, StringComparison.Ordinal)), Show(diags));
        }
        Assert.DoesNotContain(diags, d => d.Id == "VER101" && d.Severity == DiagnosticSeverity.Warning);
    }

    public static TheoryData<string> Setups => new() { "metadata", "source" };

    /// <summary>The library built by a build that ran its analyzers (or by <paramref name="build"/>), as a metadata or a source reference.</summary>
    private static MetadataReference LibraryReference(string setup, string source = Library, string build = "checked")
    {
        var (properties, generators, configure, edit) = Build(build);
        source = edit(source);
        return setup == "source"
            ? AnalyzerTestHarness.CompileLibrarySourceReference(source, "UncheckedLib", properties, generators, configure)
            : AnalyzerTestHarness.CompileLibraryReference(source, "UncheckedLib", properties, generators, configure);
    }

    /// <summary>
    /// Builds that can produce the library with Sw and Pick in it, so it must not tell other assemblies its code was
    /// checked (no <c>CheckedBuild</c> entry): one without the Verifiable analyzers' assembly (or a library built by a
    /// Verifiable from before #250), one that may lower a proof error to a warning, may pass without Z3 or proves only some
    /// methods, one with the analyzers switched off or a design-time build, and every way to lower or switch off a
    /// Verifiable diagnostic: <c>&lt;NoWarn&gt;</c>, a <c>.globalconfig</c> severity, a category severity, a
    /// <c>#pragma</c>, a <c>[SuppressMessage]</c>. Also a module initializer that is not <c>[Verifiable]</c>.
    /// </summary>
    public static readonly string[] UncheckedBuildNames =
    [
        "no-analyzers", "weakened", "missing-z3", "scope", "run-analyzers-false", "run-analyzers-during-build-false",
        "skip-analyzers", "design-time", "nowarn", "globalconfig", "category", "pragma", "suppress-message", "module-initializer",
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
            "no-analyzers" => (null, AnalyzerTestHarness.CreateDefaultGenerators(null), null, Same),
            "weakened" => (With("build_property.VerifiableAllowWeakenedProofs", "true"), null, null, Same),
            "missing-z3" => (With("build_property.VerifiableAllowMissingZ3", "1"), null, null, Same),
            "scope" => (With("build_property.VerifiableScope", "L.Lib.Plain"), null, null, Same),
            "run-analyzers-false" => (With("build_property.RunAnalyzers", "false"), null, null, Same),
            "run-analyzers-during-build-false" => (With("build_property.RunAnalyzersDuringBuild", "false"), null, null, Same),
            "skip-analyzers" => (With("build_property._SkipAnalyzers", "true"), null, null, Same),
            "design-time" => (new Dictionary<string, string> { ["build_property.DesignTimeBuild"] = "true", ["build_property.VerifiableIdeLiveProving"] = "cache-only" }, null, null, Same),
            "nowarn" => (null, null, o => o.WithSpecificDiagnosticOptions(new Dictionary<string, ReportDiagnostic> { ["VER101"] = ReportDiagnostic.Suppress, ["VER107"] = ReportDiagnostic.Suppress }), Same),
            "globalconfig" => (null, null, o => o.WithSyntaxTreeOptionsProvider(new GlobalSeverity("VER101", ReportDiagnostic.Warn)), Same),
            "category" => (With("dotnet_analyzer_diagnostic.category-verifiable.smt.severity", "none"), null, null, Same),
            "pragma" => (null, null, null, s => s.Replace("#pragma warning disable CS8509", "#pragma warning disable CS8509, VER101, VER107")),
            "suppress-message" => (null, null, null, s => s.Replace("[Verifiable] public static class Lib", "[Verifiable, System.Diagnostics.CodeAnalysis.SuppressMessage(\"Verifiable\", \"VER101\")] public static class Lib")),
            "module-initializer" => (null, null, null, s => s + "\ninternal static class Boot { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Init() { } }\n"),
            _ => throw new ArgumentOutOfRangeException(nameof(build)),
        };
    }

    private static IReadOnlyDictionary<string, string> With(string key, string value) =>
        new Dictionary<string, string>(AnalyzerTestHarness.CheckedBuild) { [key] = value };

    /// <summary>A <c>.globalconfig</c> that sets one diagnostic's severity, as the compiler passes it.</summary>
    private sealed class GlobalSeverity(string id, ReportDiagnostic severity) : SyntaxTreeOptionsProvider
    {
        public override GeneratedKind IsGenerated(SyntaxTree tree, System.Threading.CancellationToken cancellationToken) => GeneratedKind.Unknown;

        public override bool TryGetDiagnosticValue(SyntaxTree tree, string diagnosticId, System.Threading.CancellationToken cancellationToken, out ReportDiagnostic result)
        {
            result = ReportDiagnostic.Default;
            return false;
        }

        public override bool TryGetGlobalDiagnosticValue(string diagnosticId, System.Threading.CancellationToken cancellationToken, out ReportDiagnostic result)
        {
            result = diagnosticId == id ? severity : ReportDiagnostic.Default;
            return diagnosticId == id;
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
        Assert.Contains(diags, d => d.Id == "VER101" && d.GetMessage().Contains("does not record it as checked", StringComparison.Ordinal));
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
            """, "RecordsLib", AnalyzerTestHarness.CheckedBuild, null));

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

    public static TheoryData<string> UncheckedBuildData() => new(UncheckedBuildNames);

    /// <summary>A build that may pass unchecked writes no <c>CheckedBuild</c> entry, so its <c>Checked</c> entries count for nothing.</summary>
    [Theory]
    [MemberData(nameof(UncheckedBuildData))]
    public void Library_BuildThatMayPassUnchecked_IsNotACheckedBuild(string build)
    {
        Assert.Empty(RecordedChecked(LibraryReference("metadata", Library, build)));
        Assert.NotEmpty(RecordedChecked(LibraryReference("metadata", Library)));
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
            unrecorded.Any(d => d.Id == "VER101" && d.Severity == DiagnosticSeverity.Error &&
                                d.GetMessage().Contains(named, StringComparison.Ordinal) && d.GetMessage().Contains("does not record it as checked", StringComparison.Ordinal)),
            Show(unrecorded));

        var recorded = await Analyze(caller, LibraryReference("metadata", MembersLibrary));
        Assert.DoesNotContain(recorded, d => d.GetMessage().Contains("does not record it as checked", StringComparison.Ordinal));
    }

    // ---- The same compilation ---------------------------------------------------------------------------------------

    /// <summary>The issue's example in one compilation: Sw and Pick are errors even though nothing here names them.</summary>
    [Fact]
    public async Task SameAssembly_UncheckedMethodNothingCalls_IsAnError()
    {
        var diags = await Analyze(Library.Replace("namespace L;", "namespace L;\n[Verifiable] public static class Unused { public static int K(Shape s) => s switch { Square => 1, _ => 0 } is var k ? k : 0; }"));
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
        Assert.DoesNotContain(diags, d => d.Id == "VER101" && d.Severity == DiagnosticSeverity.Warning);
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
            AnalyzerTestHarness.CollectDefaultReferences(null));
        var isVerifiedScope = typeof(Verifiable.Generators.ContractMetadataGenerator).GetMethod(
            "IsVerifiedScope", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var types = compilation.GlobalNamespace.GetNamespaceMembers().Single(n => n.Name == "S").GetTypeMembers();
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

    private static HashSet<string> Recorded(MetadataReference library, string kind)
    {
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("Reader", references: [.. AnalyzerTestHarness.CollectDefaultReferences(null), library]);
        var assembly = (IAssemblySymbol)compilation.GetAssemblyOrModuleSymbol(library)!;
        var entries = assembly.GetAttributes()
            .Where(a => a.AttributeClass?.Name == "VerifiableContractMetadataAttribute")
            .Select(a => (Id: (string)a.ConstructorArguments[0].Value!, Kind: (string)a.ConstructorArguments[1].Value!))
            .ToList();
        var checkedBuild = entries.Contains((assembly.Name, "CheckedBuild"));
        return kind == "Checked" && !checkedBuild
            ? new HashSet<string>(StringComparer.Ordinal)
            : entries.Where(e => e.Kind == kind).Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
    }
}
