using System;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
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
        var library = AnalyzerTestHarness.LibraryCompilation(source, "Runtime", buildProperties: null, generators: null, extraReferences: null);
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
