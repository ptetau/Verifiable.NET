using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #306. A library whose build loses its checked status (<c>CheckedBuild = withheld:...</c>) is told so in its own build
/// (<c>VER109</c>, a warning), and a caller of a library built by another checked-build format is told that, not that the
/// library holds nothing. Only wording changes for the caller: such a library is still not believed.
/// </summary>
public class CheckedBuildWithheldTests
{
    private const string CheckedLibrary = """
        using Verifiable.Contracts;
        namespace L;
        [Verifiable] public static class Lib
        {
            public static int Next(int x) { Spec.Requires(x < 100, "small"); Spec.Ensures<int>(r => r == x + 1, "next"); return x + 1; }
        }
        """;

    private static List<Diagnostic> Ver109(string source, IReadOnlyDictionary<string, string>? properties, Func<CSharpCompilationOptions, CSharpCompilationOptions>? configure = null, params SyntaxTree[] extra)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Preview);
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable);
        var compilation = CSharpCompilation.Create(
            "WithheldLib",
            [CSharpSyntaxTree.ParseText(source, parse, path: "Lib.cs"), .. extra],
            AnalyzerTestHarness.CollectDefaultReferences(extraReferences: null),
            configure is null ? options : configure(options));
        CSharpGeneratorDriver.Create([new VerifiedBuildGenerator().AsSourceGenerator()], parseOptions: parse, optionsProvider: AnalyzerTestHarness.GeneratorOptions(properties))
            .RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics);
        return diagnostics.Where(d => string.Equals(d.Id, "VER109", StringComparison.Ordinal)).ToList();
    }

    private static string Text(Diagnostic d) => d.GetMessage(CultureInfo.InvariantCulture);

    private static Dictionary<string, string> With(string key, string value) =>
        new(AnalyzerTestHarness.CheckedBuild, StringComparer.Ordinal) { [key] = value };

    /// <summary>Control: a normal checked build says nothing.</summary>
    [Fact]
    public void CheckedBuild_ReportsNothing() => Assert.Empty(Ver109(CheckedLibrary, null));

    /// <summary>The repro of the issue: a bare pragma in an unrelated vendored file, which VER107 does not see.</summary>
    [Fact]
    public void BarePragmaInVendoredFile_IsReported_NamingTheFile()
    {
        var vendor = CSharpSyntaxTree.ParseText("#pragma warning disable\nnamespace V { public class Vendored { } }\n", new CSharpParseOptions(LanguageVersion.Preview), path: "Vendor.cs");
        var diag = Assert.Single(Ver109(CheckedLibrary, null, configure: null, vendor));
        Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
        Assert.Contains("withheld:diagnostics-weakened", Text(diag), StringComparison.Ordinal);
        Assert.Contains("Vendor.cs", Text(diag), StringComparison.Ordinal);
        Assert.Contains("#pragma warning disable", Text(diag), StringComparison.Ordinal);
        Assert.Contains("WithheldLib", Text(diag), StringComparison.Ordinal);
    }

    [Fact]
    public void NoWarn_IsReported_NamingTheDiagnostic()
    {
        var diag = Assert.Single(Ver109(CheckedLibrary, null,
            o => o.WithSpecificDiagnosticOptions(new Dictionary<string, ReportDiagnostic>(StringComparer.Ordinal) { ["VER102"] = ReportDiagnostic.Suppress })));
        Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
        Assert.Contains("VER102", Text(diag), StringComparison.Ordinal);
        Assert.Contains("NoWarn", Text(diag), StringComparison.Ordinal);
    }

    [Fact]
    public void SuppressMessage_IsReported()
    {
        var source = CheckedLibrary.Replace("[Verifiable] public static class Lib", "[Verifiable, System.Diagnostics.CodeAnalysis.SuppressMessage(\"Verifiable\", \"VER102\")] public static class Lib", StringComparison.Ordinal);
        var diag = Assert.Single(Ver109(source, null));
        Assert.Contains("withheld:diagnostics-weakened", Text(diag), StringComparison.Ordinal);
        Assert.Contains("VER102", Text(diag), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("build_property.VerifiableAllowWeakenedProofs", "true", "proofs-weakened", "VerifiableAllowWeakenedProofs")]
    [InlineData("build_property.RunAnalyzers", "false", "analyzers-skipped", "RunAnalyzers")]
    [InlineData("build_property.VerifiableClosedEnums", "true", "caller-assumptions", "VerifiableClosedEnums")]
    public void PropertyThatWeakensTheBuild_IsReported_NamingTheReason(string key, string value, string reason, string named)
    {
        var diag = Assert.Single(Ver109(CheckedLibrary, With(key, value)));
        Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
        Assert.Contains("withheld:" + reason, Text(diag), StringComparison.Ordinal);
        Assert.Contains(named, Text(diag), StringComparison.Ordinal);
    }

    [Fact]
    public void HiddenProperty_NamesIt()
    {
        var hidden = AnalyzerTestHarness.CheckedBuild.Where(p => !string.Equals(p.Key, "build_property.VerifiableScope", StringComparison.Ordinal)).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        var diag = Assert.Single(Ver109(CheckedLibrary, hidden));
        Assert.Contains("withheld:hidden-property:VerifiableScope", Text(diag), StringComparison.Ordinal);
    }

    /// <summary>A design-time build (an IDE's) ships nothing, so it is not told off.</summary>
    [Fact]
    public void DesignTimeBuild_ReportsNothing() => Assert.Empty(Ver109(CheckedLibrary, With("build_property.DesignTimeBuild", "true")));

    private static Task<System.Collections.Immutable.ImmutableArray<Diagnostic>> Consumer(string format)
    {
        var library = AnalyzerTestHarness.CompileLibraryReference($$"""
            using Verifiable.Contracts;
            [assembly: VerifiableContractMetadata("T:F.Api", "Checked", "true")]
            [assembly: VerifiableContractMetadata("M:F.Api.Next(System.Int32)", "Checked", "true")]
            [assembly: VerifiableContractMetadata("FormatLib", "CheckedBuild", "{{format}}")]
            namespace F;
            public static class Api { public static int Next(int x) => x; }
            """, "FormatLib", buildProperties: null, []);
        return AnalyzerTestHarness.AnalyzeWithReferencesAsync("""
            using Verifiable.Contracts;
            [Verifiable] public static class App
            {
                public static int G(int x) => F.Api.Next(x);
            }
            """, [library], buildProperties: null, extraGenerators: null, new Verifiable.Analyzers.Smt.VerifiableSmtAnalyzer());
    }

    private static string RefusalOf(System.Collections.Immutable.ImmutableArray<Diagnostic> diags) =>
        Text(Assert.Single(diags, d => string.Equals(d.Id, "VER101", StringComparison.Ordinal) && Text(d).Contains("FormatLib", StringComparison.Ordinal)));

    /// <summary>A library of an older format is named as such, and still not believed.</summary>
    [Theory]
    [InlineData("1")]
    [InlineData("13")]
    [InlineData("11")]
    [InlineData("10")]
    [InlineData("15")]
    [InlineData("14")]
    [InlineData("16")]
    [InlineData("18")]
    [InlineData("19")]
    [InlineData("21")]
    [InlineData("25")]
    [InlineData("9")] // Numbers, not text: "9" sorts after the two-digit current format.
    public async Task OlderFormat_SaysSo_AndIsStillRefused(string format)
    {
        var message = RefusalOf(await Consumer(format + ";" + Verifiable.Shared.CheckedCodeRules.VerifiableVersion));
        Assert.Contains("older Verifiable", message, StringComparison.Ordinal);
        Assert.Contains("checked-build format " + format, message, StringComparison.Ordinal);
        Assert.Contains("needs " + Verifiable.Shared.CheckedCodeRules.CheckedBuildFormat, message, StringComparison.Ordinal);
        Assert.Contains("rebuild", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NewerFormat_SaysSo_AndIsStillRefused()
    {
        var message = RefusalOf(await Consumer("29;" + Verifiable.Shared.CheckedCodeRules.VerifiableVersion));
        Assert.Contains("newer Verifiable", message, StringComparison.Ordinal);
        Assert.Contains("checked-build format 29", message, StringComparison.Ordinal);
    }

    /// <summary>A value that is no format number keeps the general wording.</summary>
    [Theory]
    [InlineData("true")]
    [InlineData("withheld:diagnostics-weakened")]
    public async Task OtherEntries_KeepTheGeneralWording(string value)
    {
        var message = RefusalOf(await Consumer(value));
        Assert.Contains("does not record it as checked", message, StringComparison.Ordinal);
        Assert.DoesNotContain("older Verifiable", message, StringComparison.Ordinal);
    }
}
