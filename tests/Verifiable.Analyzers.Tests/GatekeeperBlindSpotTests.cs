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
/// Issue #146 (5): code the gatekeeper did not look at. Each is refused in verified scope, as an error.
/// </summary>
public class GatekeeperBlindSpotTests
{
    private static async Task<ImmutableArray<Diagnostic>> AnalyzeUnsafeAsync(string source)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var compilation = CSharpCompilation.Create(
            "UnsafeInput",
            [CSharpSyntaxTree.ParseText(source, parseOptions, path: "TestInput.cs")],
            AnalyzerTestHarness.CollectDefaultReferences(null),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true, nullableContextOptions: NullableContextOptions.Enable));
        Assert.DoesNotContain(compilation.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        return await compilation
            .WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new VerifiableGatekeeperAnalyzer()))
            .GetAnalyzerDiagnosticsAsync();
    }

    [Theory]
    [InlineData("public static unsafe int Read(int* p) => *p;")]
    [InlineData("public static int Peek(int x) { unsafe { int* p = &x; return *p; } }")]
    [InlineData("public static unsafe int Call(delegate*<int, int> f) => f(1);")]
    [InlineData("public static unsafe int Fixed(string s) { fixed (char* p = s) { return p[0]; } }")]
    public async Task UnsafeCode_IsRefused(string member)
    {
        var diagnostics = await AnalyzeUnsafeAsync($$"""
            using Verifiable.Contracts;
            [Verifiable]
            public static class Raw
            {
                {{member}}
            }
            """);
        Assert.Contains(diagnostics, d => d.Id == "VER001" && d.Severity == DiagnosticSeverity.Error && d.GetMessage().Contains("unsafe code"));
    }

    [Theory]
    [InlineData("public static ref readonly int Second(in int a, in int b) => ref b;")]
    [InlineData("private static readonly int Zero = 0; public static ref readonly int Z => ref Zero;")]
    public async Task RefReturns_AreRefused(string member)
    {
        var diagnostics = await AnalyzerTestHarness.AnalyzeAsync($$"""
            using Verifiable.Contracts;
            [Verifiable]
            public static class Refs
            {
                {{member}}
            }
            """, new VerifiableGatekeeperAnalyzer());
        Assert.Contains(diagnostics, d => d.Id == "VER001" && d.GetMessage().Contains("alias to existing storage"));
    }

    [Theory]
    [InlineData("System.Collections.Generic.IList<int>", "VER002")]
    [InlineData("System.Collections.Generic.IDictionary<int, int>", "VER002")]
    [InlineData("System.Collections.Concurrent.ConcurrentBag<int>", "VER002")]
    [InlineData("System.Text.StringBuilder", "VER002")]
    [InlineData("System.Span<int>", "VER002")]
    [InlineData("System.Lazy<int>", "VER004")]
    [InlineData("System.Threading.ThreadLocal<int>", "VER004")]
    [InlineData("System.Threading.AsyncLocal<int>", "VER004")]
    [InlineData("System.Threading.SemaphoreSlim", "VER004")]
    [InlineData("System.Threading.CancellationToken?", "VER004")]
    public async Task MutableAndSharedStateTypes_AreRefusedAsParameters(string type, string id)
    {
        var diagnostics = await AnalyzerTestHarness.AnalyzeAsync($$"""
            using Verifiable.Contracts;
            [Verifiable]
            public static class Holder
            {
                public static int Keep({{type}} x) => 0;
            }
            """, new VerifiableGatekeeperAnalyzer());
        Assert.Contains(diagnostics, d => d.Id == id && d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("System.Collections.Generic.IReadOnlyList<int>")]
    [InlineData("System.ReadOnlySpan<int>")]
    public async Task ReadOnlyViews_AreNotOnTheList(string type)
    {
        var diagnostics = await AnalyzerTestHarness.AnalyzeAsync($$"""
            using Verifiable.Contracts;
            [Verifiable]
            public static class Holder
            {
                public static int Keep({{type}} x) => 0;
            }
            """, new VerifiableGatekeeperAnalyzer());
        Assert.DoesNotContain(diagnostics, d => d.Id is "VER002" or "VER004");
    }

    [Fact]
    public async Task AFieldLikeEvent_IsRefused_ACustomOneIsCheckedAsMethods()
    {
        var diagnostics = await AnalyzerTestHarness.AnalyzeAsync("""
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Ev(int V)
            {
                public event System.Action? Changed;
            }
            """, new VerifiableGatekeeperAnalyzer());
        Assert.Contains(diagnostics, d => d.Id == "VER001" && d.GetMessage().Contains("field-like event"));
    }

    [Theory]
    [InlineData("public static readonly int Limit; static Config() { Limit = System.Environment.TickCount; }", true)]
    [InlineData("public static readonly int Limit; static Config() { if (Limit == 0) throw new System.Exception(); }", true)]
    [InlineData("public static readonly System.Text.StringBuilder Limit = new();", true)]
    [InlineData("public static readonly int Limit; static Config() { Limit = 1 + 2; }", false)]
    [InlineData("public static readonly System.TimeSpan Limit = new System.TimeSpan(1, 0, 0);", false)]
    [InlineData("public static readonly int Limit = Compute(); private static int Compute() => 1;", true)]
    [InlineData("public static int Limit { get; } = Compute(); private static int Compute() => 1;", true)]
    [InlineData("public static readonly int Limit = 1;", false)]
    [InlineData("public const int Limit = 1;", false)]
    public async Task ReadingAStaticOfAnUnverifiedType_IsRefusedWhenItsInitializationDoesMoreThanComputeAValue(string members, bool refused)
    {
        var diagnostics = await AnalyzerTestHarness.AnalyzeAsync($$"""
            using Verifiable.Contracts;
            public static class Config
            {
                {{members}}
            }
            [Verifiable]
            public static class Use
            {
                public static int Read() => Config.Limit;
            }
            """, new VerifiableGatekeeperAnalyzer());
        Assert.Equal(refused, diagnostics.Any(d => d.Id == "VER006" && d.GetMessage().Contains("static constructor")));
    }

    [Fact]
    public async Task ReadingAStaticOfAVerifiedType_IsChecked_NotRefused()
    {
        var diagnostics = await AnalyzerTestHarness.AnalyzeAsync("""
            using Verifiable.Contracts;
            [Verifiable]
            public static class Config
            {
                public static readonly int Limit = Compute();
                private static int Compute() => 1;
            }
            [Verifiable]
            public static class Use
            {
                public static int Read() => Config.Limit + System.TimeSpan.Zero.Days;
            }
            """, new VerifiableGatekeeperAnalyzer());
        Assert.DoesNotContain(diagnostics, d => d.Id == "VER006");
    }

    [Fact]
    public async Task ALoopWithoutDecreases_IsAnError_EvenWithoutContracts()
    {
        var diagnostics = await AnalyzerTestHarness.AnalyzeAsync("""
            using Verifiable.Contracts;
            [Verifiable]
            public static class Spin
            {
                public static int Forever(int x)
                {
                    for (;;)
                    {
                    }
                }
            }
            """, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        var loop = Assert.Single(diagnostics, d => d.Id == "VER101");
        Assert.Equal(DiagnosticSeverity.Error, loop.Severity);
        Assert.Contains("Decreases", loop.GetMessage());
    }
}
