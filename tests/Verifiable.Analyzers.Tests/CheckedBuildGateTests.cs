using System;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #394. Nothing a library's metadata says is used unless its record is believed. Each library here runs code that breaks
/// the contract its metadata exports: a caller of another version must not prove the claim from it.
/// </summary>
public class CheckedBuildGateTests
{
    private const string Source = """
        using Verifiable.Contracts;
        [assembly: VerifiableContractMetadata("M:L.Box.Ok", "Invariant", "__verifiable_this.V > 0", "pos")]
        [assembly: VerifiableContractMetadata("M:L.Lib.Pos(System.Int32)", "Body", "true")]
        [assembly: VerifiableContractMetadata("M:L.Lib.Get", "Ensures", "__verifiable_result > 0", "pos")]
        [assembly: VerifiableContractMetadata("M:L.Lib.Get", "Checked", "true")]
        [assembly: VerifiableContractMetadata("M:L.Lib.Pos(System.Int32)", "Checked", "true")]
        [assembly: VerifiableContractMetadata("T:L.Lib", "Checked", "true")]
        [assembly: VerifiableContractMetadata("GateLib", "CheckedBuild", "__STAMP__")]
        namespace L;
        public readonly struct Box
        {
            public readonly int V;
            [Invariant("pos")] public bool Ok() => V > 0;
        }
        public static class Lib
        {
            public static bool Pos(int x) => false;
            public static int Get() => -1;
        }
        """;

    private static Compilation Library(string stamp) =>
        AnalyzerTestHarness.LibraryCompilation(Source.Replace("__STAMP__", stamp, StringComparison.Ordinal), "GateLib",
            buildProperties: null, generators: [], extraReferences: null);

    private static Task<ImmutableArray<Diagnostic>> Analyze(string stamp, string method) =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            $"using Verifiable.Contracts;\nusing L;\n[Verifiable] public static class App {{ {method} }}",
            [Library(stamp).ToMetadataReference()], buildProperties: null, extraGenerators: null,
            new Verifiable.Analyzers.Smt.VerifiableSmtAnalyzer());

    private const string FromInvariant = """public static int G(Box b) { Spec.Ensures<int>(r => r > 0, "c"); return b.V; }""";
    private const string FromBody = """public static int G() { Spec.Ensures<int>(r => Lib.Pos(r), "c"); return 1; }""";
    private const string FromEnsures = """public static int G() { Spec.Ensures<int>(r => r > 0, "c"); return Lib.Get(); }""";

    /// <summary>The run-time witness: each claim is false when the code runs.</summary>
    [Fact]
    public void TheLibraryBreaksEachContract()
    {
        using var image = new MemoryStream();
        Assert.True(Library("15").Emit(image).Success);
        var assembly = Assembly.Load(image.ToArray());
        var box = assembly.GetType("L.Box")!;
        var lib = assembly.GetType("L.Lib")!;
        Assert.Equal(0, box.GetField("V")!.GetValue(Activator.CreateInstance(box)));
        Assert.False(Assert.IsType<bool>(lib.GetMethod("Pos")!.Invoke(null, [1])));
        Assert.Equal(-1, lib.GetMethod("Get")!.Invoke(null, []));
    }

    /// <summary>Control: a believed record's contracts are used, so the refusals below are the gate's.</summary>
    [Theory]
    [InlineData(FromInvariant)]
    [InlineData(FromBody)]
    [InlineData(FromEnsures)]
    public async Task SameVersion_UsesTheContract(string method) =>
        Assert.DoesNotContain(await Analyze(Verifiable.Shared.CheckedCodeRules.CheckedBuildStamp, method), d => d.Severity == DiagnosticSeverity.Error);

    [Theory]
    [InlineData(FromInvariant)]
    [InlineData(FromBody)]
    [InlineData(FromEnsures)]
    public async Task NoVersion_RefusesNamingBothVersions(string method)
    {
        var refusal = Assert.Single(await Analyze("15", method), d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("VER101", refusal.Id);
        var message = refusal.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("Verifiable version not recorded", message, StringComparison.Ordinal);
        Assert.Contains("this is version " + Verifiable.Shared.CheckedCodeRules.VerifiableVersion, message, StringComparison.Ordinal);
    }
}
