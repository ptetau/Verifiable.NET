using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #413: a diagnostic may not point into another compilation. Through a source reference a symbol's location is there, and
/// reporting it threw (AD0001), so the diagnostic was lost. Each case is reported here, without the other location.
/// </summary>
public class ForeignLocationTests
{
    private const string Library = """
        using Verifiable.Contracts;
        namespace L;
        [Verifiable] public static class Api
        {
            [InboundPort] public static int Port(int x) => x;
            public static int Positive(int x) { Spec.Requires(x > 0, "p"); return x; }
        }
        [Refined<int>("p")] public readonly partial record struct R { public static bool IsValid(int v) => v > 0; }
        [Verifiable] public sealed record Rec(int N) { [Invariant("n")] public bool Ok() => N >= 0; }
        """;

    private static readonly Dictionary<string, string> Enforced = new(StringComparer.Ordinal) { ["build_property.VerifiableEnforceInboundBoundary"] = "true" };

    [Theory]
    [InlineData("public static class U { public static int Go() => L.Api.Port(1); }", "VER008")]
    [InlineData("public static class U { public static System.Func<int, int> Go() => L.Api.Port; }", "VER008")]
    [InlineData("public static class U { public static int Go() => L.Api.Positive(-1); }", "VER008")]
    [InlineData("public static class U { public static L.R Go() => default; }", "VER008")]
    [InlineData("public static class U { public static L.Rec Go(L.Rec r) => r with { N = -1 }; }", "VER008")]
    [InlineData("[Verifiable] public static class P { public static L.R Go(int x) => L.R.From(x); }", "VER102")]
    [InlineData("[Verifiable] public static class P { public static L.Rec Go(int x) => new L.Rec(x); }", "VER102")]
    public async Task SourceReference_TheDiagnosticIsReported(string app, string id)
    {
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync("using Verifiable.Contracts;\n" + app,
            [AnalyzerTestHarness.CompileLibrarySourceReference(Library, "ForeignLib")], Enforced, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer(), new InboundBoundaryAnalyzer());
        var shown = string.Join('\n', diags.Select(d => d.Id + " " + d.GetMessage(CultureInfo.InvariantCulture).Split('\n')[0]));
        Assert.False(diags.Any(d => string.Equals(d.Id, "AD0001", StringComparison.Ordinal)), shown);
        Assert.True(diags.Any(d => string.Equals(d.Id, id, StringComparison.Ordinal)), shown);
    }
}
