using System;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Analyzers.Smt;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>Code the runtime runs with no call in the source: module initializers and finalizers (#330, #420).</summary>
public class RuntimeCalledCodeTests
{
    private const string Usings = """
        using System;
        using System.Runtime.CompilerServices;
        using Verifiable.Contracts;

        """;

    private const string Proved = """

        [Verifiable] public static class P { public static int Seven() { Spec.Ensures<int>(r => r == 7, "s"); return 7; } }
        """;

    private const string Throws = "=> throw new InvalidOperationException();";

    // Armed only while the test calls the finalizer: thrown from the runtime's own thread it would stop the test host.
    private const string ThrowsWhenArmed = "{ if (Armed.On) throw new InvalidOperationException(); }";

    private static Task<ImmutableArray<Diagnostic>> Analyze(string source, params MetadataReference[] references) =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, references, AnalyzerTestHarness.CheckedBuild, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());

    private static Diagnostic[] Errors(ImmutableArray<Diagnostic> diagnostics) =>
        [.. diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)];

    private static async Task AssertRefused(string source, string named, params MetadataReference[] references)
    {
        var errors = Errors(await Analyze(source, references).ConfigureAwait(false));
        Assert.Contains(errors, d => string.Equals(d.Id, "VER006", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains(named, StringComparison.Ordinal));
    }

    private static async Task AssertAccepted(string source, params MetadataReference[] references)
    {
        var errors = Errors(await Analyze(source, references).ConfigureAwait(false));
        Assert.True(errors.Length == 0, string.Join('\n', errors.Select(d => d.ToString())));
    }

    private static Assembly Load(string source)
    {
        return Emit(AnalyzerTestHarness.LibraryCompilation(source, "Runtime", buildProperties: null, generators: null, extraReferences: null));
    }

    private static Assembly Emit(Compilation library)
    {
        using var pe = new MemoryStream();
        var emitted = library.Emit(pe);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));
        pe.Position = 0;
        var context = new AssemblyLoadContext("runtime-called-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        context.Resolving += (_, assembly) => string.Equals(assembly.Name, typeof(Spec).Assembly.GetName().Name, StringComparison.Ordinal) ? typeof(Spec).Assembly : null;
        return context.LoadFromStream(pe);
    }

    [Fact]
    public async Task UncheckedModuleInitializer_InOneAssembly_IsRefused()
    {
        var source = Usings + "static class Init { [ModuleInitializer] public static void Go() " + Throws + " }" + Proved;

        // The witness: the proved method cannot be run at all.
        var seven = Load(source).GetType("P")!.GetMethod("Seven")!;
        var thrown = Assert.ThrowsAny<Exception>(() => seven.Invoke(obj: null, parameters: null));
        Assert.IsType<InvalidOperationException>(thrown.GetBaseException());

        await AssertRefused(source, "Init.Go");
    }

    [Theory]
    [InlineData("[Unverifiable] static class Init { [ModuleInitializer] public static void Go() { } }")]
    [InlineData("static class Init { [ModuleInitializer, Unverifiable] public static void Go() { } }")]
    [InlineData("[VerifiableCandidate] static class Init { [ModuleInitializer] public static void Go() { } }")]
    public async Task UncheckedModuleInitializer_IsRefused_WhateverItDoes(string initializer) =>
        await AssertRefused(Usings + initializer + Proved, "Init.Go");

    [Theory]
    [InlineData("")]
    [InlineData("[Verifiable] static class Init { [ModuleInitializer] public static void Go() { } }")]
    [InlineData("static class Init { [ModuleInitializer, PureAxiom] public static void Go() " + Throws + " }")]
    [InlineData("static class Init { [ModuleInitializer] public static void Go() " + Throws + " }\n[assembly: TrustedModuleInitializer(\"Init.Go\", \"the test runner writes it\")]")]
    public async Task NoCheckedOrTrustedModuleInitializer_IsAccepted(string initializer)
    {
        var (attribute, rest) = initializer.IndexOf("[assembly", StringComparison.Ordinal) is var at && at >= 0
            ? (initializer[at..], initializer[..at])
            : ("", initializer);
        await AssertAccepted(Usings + attribute + "\n" + rest + Proved);
    }

    [Fact]
    public async Task ProjectWithNoVerifiableCode_IsNotReported() =>
        await AssertAccepted(Usings + "static class Init { [ModuleInitializer] public static void Go() " + Throws + " }");

    [Theory]
    [InlineData("public class Dto { public int X { get; set; } }")]
    [InlineData("public struct Point { public int X; }")]
    [InlineData("public record Pair(int A, int B);")]
    [InlineData("public enum Colour { Red }")]
    public async Task CompilerWrittenMembers_DoNotMakeAProjectVerifiable(string type) =>
        await AssertAccepted(Usings + "static class Init { [ModuleInitializer] public static void Go() " + Throws + " }\n" + type);

    [Theory]
    [InlineData("pragma")]
    [InlineData("attribute")]
    [InlineData("assembly attribute")]
    [InlineData("severity")]
    public async Task GeneratedModuleInitializer_CannotHideTheReport(string hiddenBy)
    {
        // An assembly-wide [SuppressMessage] hides VER006 itself; VER110, which it cannot hide, then fails the build.
        var (top, attribute, id, named) = hiddenBy switch
        {
            "pragma" => ("#pragma warning disable\n", "", "VER006", "Init.Go"),
            "attribute" => ("", """[System.Diagnostics.CodeAnalysis.SuppressMessage("Verifiable", "VER006")] """, "VER006", "Init.Go"),
            "assembly attribute" => ("""
                [assembly: System.Diagnostics.CodeAnalysis.SuppressMessage("Verifiable", "VER006")]

                """, "", "VER110", "VER006"),
            "severity" => ("", "", "VER006", "Init.Go"),
            _ => throw new ArgumentOutOfRangeException(nameof(hiddenBy)),
        };
        var generated = "// <auto-generated/>\n" + top + "static class Init { " + attribute + "[System.Runtime.CompilerServices.ModuleInitializer] internal static void Go() => throw new System.InvalidOperationException(); }";
        var compilation = WithGenerated(generated, severity: string.Equals(hiddenBy, "severity", StringComparison.Ordinal));

        var seven = Emit(compilation).GetType("P")!.GetMethod("Seven")!;
        var thrown = Assert.ThrowsAny<Exception>(() => seven.Invoke(obj: null, parameters: null));
        Assert.IsType<InvalidOperationException>(thrown.GetBaseException());

        await AssertStillReported(compilation, id, named);
    }

    [Theory]
    [InlineData("#pragma warning disable\npublic sealed record C { [Verifiable.Contracts.Unverifiable] ~C() => throw new System.InvalidOperationException(); }", "[Verifiable] public sealed partial record Other;", "C.~C")]
    [InlineData("#pragma warning disable\npublic record B { ~B() { } }", "[Verifiable] public sealed record C : B;", "B.~B")]
    public async Task FinalizerInAGeneratedFile_CannotHideTheReport(string generated, string written, string named)
    {
        // The first type is made [Verifiable] by the assembly, so the generated file holds the finalizer of a verified type.
        var compilation = WithGenerated(
            "// <auto-generated/>\n" + generated, severity: false,
            written: (named.StartsWith('C') ? "[assembly: Verifiable]\n" : "") + written);

        await AssertStillReported(compilation, "VER006", named);
    }

    [Fact]
    public async Task LibraryWithAHiddenGeneratedInitializer_IsNotBelieved()
    {
        var generated = CSharpSyntaxTree.ParseText(
            "// <auto-generated/>\n#pragma warning disable\nstatic class Init { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Go() { } }",
            new CSharpParseOptions(LanguageVersion.Preview), path: "Init.g.cs");
        var library = AnalyzerTestHarness.CompileLibraryReference(Usings + Proved, "HiddenLib", buildProperties: null, generators: null,
            configure: null, extraReferences: null, [generated]);

        var errors = Errors(await Analyze(Usings + "[Verifiable] public static class App { public static int F() => P.Seven(); }", library));

        Assert.Contains(errors, d => string.Equals(d.Id, "VER101", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GeneratedInitializer_ThatTheCheckedBuildRecordCannotSee_IsRefused()
    {
        // VerifiedBuildGenerator sees no other generator's output, so it records this library as checked.
        var library = LibraryWithGenerator("public sealed record Box { public int A { get; init; } }", "static class Boot { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Go() => throw new System.InvalidOperationException(); }");
        const string app = "[Verifiable] public static class App { public static int Zero() { Spec.Ensures<int>(r => r == 0, \"s\"); var b = new Box(); _ = b.A; return 0; } }";

        // The witness: the app's proved method cannot use the library's plain record.
        var assembly = Emit(library);
        var thrown = Assert.ThrowsAny<Exception>(() => Activator.CreateInstance(assembly.GetType("Box")!));
        Assert.IsType<InvalidOperationException>(thrown.GetBaseException());
        Assert.Empty(Errors(await Analyze(Usings + app, library.ToMetadataReference())));

        await AssertStillReported(library, "VER006", "Boot.Go");
    }

    [Theory]
    [InlineData("", "static class Extra { }")]
    [InlineData("static class Init { [System.Runtime.CompilerServices.ModuleInitializer, Verifiable.Contracts.PureAxiom] internal static void Go() { } }", "static class Extra { }")]
    [InlineData("", "static class Boot { [System.Runtime.CompilerServices.ModuleInitializer, Verifiable.Contracts.PureAxiom] internal static void Go() { } }")]
    [InlineData("static class Init { [System.Runtime.CompilerServices.ModuleInitializer] internal static void Go() { } }", "static class Extra { }")]
    public async Task PlainLibrary_WithAnAcceptedInitializer_OrOneTheRecordSees_IsNotReported(string written, string generated)
    {
        var library = LibraryWithGenerator("public sealed record Box(int A);\n" + written, generated);

        var diagnostics = await library.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new VerifiableGatekeeperAnalyzer()))
            .GetAllDiagnosticsAsync();

        Assert.Empty(Errors(diagnostics));
    }

    private static Compilation LibraryWithGenerator(string written, string generated) =>
        AnalyzerTestHarness.LibraryCompilation(Usings + written, "Lib", buildProperties: null,
            generators: [.. AnalyzerTestHarness.CreateLibraryGenerators(), new AddsSource { Source = generated }.AsSourceGenerator()], extraReferences: null);

    /// <summary>Another package's source generator.</summary>
    // No primary constructor: Semgrep cannot read one here, and then it takes the test programs in this file for code.
    private sealed class AddsSource : IIncrementalGenerator
    {
        public required string Source { get; init; }

        public void Initialize(IncrementalGeneratorInitializationContext context) =>
            context.RegisterSourceOutput(context.CompilationProvider, (output, _) => output.AddSource("Boot.g.cs", Source));
    }

    private static Compilation WithGenerated(string generated, bool severity, string written = "")
    {
        var tree = CSharpSyntaxTree.ParseText(generated, new CSharpParseOptions(LanguageVersion.Preview), path: "Init.g.cs");
        return AnalyzerTestHarness.LibraryCompilation(Usings + written + (written.Length == 0 ? Proved : ""), "Runtime", buildProperties: null,
            generators: [], extraReferences: null,
            configure: severity ? o => o.WithSyntaxTreeOptionsProvider(new SilencedGeneratedFile()) : null, extraTrees: [tree]);
    }

    private static async Task AssertStillReported(Compilation compilation, string id, string named)
    {
        var diagnostics = await compilation
            .WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer(), new ProofSuppressionAuditor()))
            .GetAllDiagnosticsAsync().ConfigureAwait(false);
        Assert.Contains(Errors(diagnostics), d => string.Equals(d.Id, id, StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains(named, StringComparison.Ordinal));
    }

    /// <summary>An <c>.editorconfig</c> section for one generated file: <c>generated_code = true</c>, and <c>VER006</c> none.</summary>
    private sealed class SilencedGeneratedFile : SyntaxTreeOptionsProvider
    {
        public override GeneratedKind IsGenerated(SyntaxTree tree, CancellationToken cancellationToken) =>
            tree.FilePath.EndsWith(".g.cs", StringComparison.Ordinal) ? GeneratedKind.MarkedGenerated : GeneratedKind.Unknown;

        public override bool TryGetDiagnosticValue(SyntaxTree tree, string diagnosticId, CancellationToken cancellationToken, out ReportDiagnostic severity)
        {
            var silenced = tree.FilePath.EndsWith(".g.cs", StringComparison.Ordinal) && string.Equals(diagnosticId, "VER006", StringComparison.Ordinal);
            severity = silenced ? ReportDiagnostic.Suppress : ReportDiagnostic.Default;
            return silenced;
        }

        public override bool TryGetGlobalDiagnosticValue(string diagnosticId, CancellationToken cancellationToken, out ReportDiagnostic severity)
        {
            severity = ReportDiagnostic.Default;
            return false;
        }
    }

    [Theory]
    [InlineData("Init.Gone", "why", "Init.Gone")]
    [InlineData("Init.Go", " ", "no reason")]
    public async Task TrustMark_ThatNamesNothingOrGivesNoReason_IsRefused(string name, string why, string message) =>
        await AssertRefused(
            Usings + $"[assembly: TrustedModuleInitializer(\"{name}\", \"{why}\")]\nstatic class Init {{ [ModuleInitializer] public static void Go() {{ }} }}" + Proved,
            message);

    [Theory]
    [InlineData("[Verifiable] public sealed record C { [Unverifiable] ~C() " + ThrowsWhenArmed + " }\npublic static class Armed { public static bool On; }", "C")]
    [InlineData("public record B { ~B() " + ThrowsWhenArmed + " }\npublic static class Armed { public static bool On; }\n[Verifiable] public sealed record C : B;", "C")]
    public async Task UncheckedFinalizer_OnAVerifiableType_IsRefused(string types, string created)
    {
        var source = Usings + types + Proved;

        // The witness: the finalizer the runtime would run throws, which stops the process.
        var assembly = Load(source);
        var type = assembly.GetType(created)!;
        var armed = assembly.GetType("Armed")!.GetField("On")!;
        var instance = Activator.CreateInstance(type)!;
        var finalize = type.GetMethod("Finalize", BindingFlags.Instance | BindingFlags.NonPublic)!;
        armed.SetValue(obj: null, value: true);
        var thrown = Assert.ThrowsAny<Exception>(() => finalize.Invoke(instance, parameters: null));
        armed.SetValue(obj: null, value: false);
        Assert.IsType<InvalidOperationException>(thrown.GetBaseException());
        GC.KeepAlive(instance);

        await AssertRefused(source, "~");
    }

    [Fact]
    public async Task UncheckedFinalizer_InheritedFromAnotherAssembly_IsRefused()
    {
        var library = AnalyzerTestHarness.CompileLibraryReference(Usings + "public record B { ~B() " + Throws + " }", "FinalizerLib");

        await AssertRefused(Usings + "[Verifiable] public sealed record C : B;" + Proved, "~B", library);
    }

    [Fact]
    public async Task CheckedFinalizer_InheritedFromAnotherAssembly_IsAccepted()
    {
        var library = AnalyzerTestHarness.CompileLibraryReference(Usings + "[Verifiable] public record B { ~B() { } }", "FinalizerLib");

        await AssertAccepted(Usings + "[Verifiable] public sealed record C : B;" + Proved, library);
    }

    [Theory]
    [InlineData("[Verifiable] public sealed record C;")]
    [InlineData("[Verifiable] public sealed record C { ~C() { } }")]
    [InlineData("public class Other { ~Other() " + Throws + " }")]
    public async Task CheckedOrNoFinalizer_AndOtherTypes_AreAccepted(string types) =>
        await AssertAccepted(Usings + types + Proved);

    [Fact]
    public async Task VerifiableFinalizer_IsProved()
    {
        var errors = Errors(await Analyze(Usings + "[Verifiable] public sealed record C { ~C() { int zero = 0; _ = 1 / zero; } }"));

        Assert.Contains(errors, d => string.Equals(d.Id, "VER102", StringComparison.Ordinal));
    }
}
