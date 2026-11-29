using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #146 (1): only members the compiler wrote are left out. A record method someone wrote is checked whatever its
/// name. The body of top-level statements (<c>&lt;Main&gt;$</c>) was already checked; a test keeps it so.
/// </summary>
public class SynthesizedMemberTests
{
    [Theory]
    [InlineData("public int Deconstruct(int x)")]
    [InlineData("public int GetHashCode(int x)")]
    [InlineData("public int PrintMembers(int x)")]
    [InlineData("public int ToString(int x)")]
    public async Task AHandWrittenRecordMethodWithASynthesizedName_IsProved(string signature)
    {
        var source = $$"""
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Meter(int V)
            {
                {{signature}}
                {
                    Spec.Ensures<int>(r => r >= 0, "Never negative.");
                    return x;
                }
            }
            """;
        var diags = await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableSmtAnalyzer());
        Assert.Contains(diags, d => d.Id == "VER102");
    }

    [Fact]
    public async Task AHandWrittenRecordToString_IsGatekept()
    {
        const string source = """
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Stamp(int V)
            {
                public override string ToString() => System.DateTime.Now.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
            }
            """;
        var diags = await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer());
        Assert.Contains(diags, d => d.Id == "VER004");
    }

    [Fact]
    public async Task CompilerWrittenRecordMembers_AreStillLeftOut()
    {
        const string source = """
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Point(int X, int Y);
            [Verifiable]
            public static class Use
            {
                public static bool Same(Point a, Point b) => a == b && a.Equals(b) && a.ToString() == b.ToString();
            }
            """;
        var diags = await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.DoesNotContain(diags, d => d.Id.StartsWith("VER") && d.Severity == DiagnosticSeverity.Error && !d.GetMessage().Contains("Point.ToString"));
    }

    [Fact]
    public async Task TopLevelStatements_AreChecked()
    {
        const string source = """
            using Verifiable.Contracts;
            [assembly: Verifiable]
            var now = System.DateTime.Now;
            return now.Year;
            """;
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var compilation = CSharpCompilation.Create(
            "TopLevel",
            [CSharpSyntaxTree.ParseText(source, parseOptions, path: "Program.cs")],
            AnalyzerTestHarness.CollectDefaultReferences(null),
            new CSharpCompilationOptions(OutputKind.ConsoleApplication, nullableContextOptions: NullableContextOptions.Enable));
        Assert.DoesNotContain(compilation.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);

        var diags = await compilation
            .WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new VerifiableGatekeeperAnalyzer()))
            .GetAnalyzerDiagnosticsAsync();
        Assert.Contains(diags, d => d.Id == "VER004");
    }
}
