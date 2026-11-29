using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #151: outside the control flow graph (a constructor body the prover follows at <c>new</c>), an operand of
/// <c>?:</c>, <c>&amp;&amp;</c>, <c>||</c> or <c>??</c> runs only on its path, so a write in it happens only there.
/// </summary>
public class ConditionalEffectsTests
{
    private static async Task<Diagnostic[]> Run(string source) =>
        (await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableSmtAnalyzer(), new VerifiableGatekeeperAnalyzer())).ToArray();

    private static string Show(Diagnostic[] diags) => string.Join("\n", diags.Select(d => $"{d.Id}: {d.GetMessage()}"));

    private static Task<Diagnostic[]> RunCtor(string ctorBody, string ensures) => Run($$"""
        using Verifiable.Contracts;
        [Verifiable] public readonly record struct P
        {
            public P(int x, bool flag)
            {
                Spec.Requires(x >= 0 && x <= 100, "Small.");
                {{ctorBody}}
            }
            public int A { get; }
            public int B { get; }
        }
        [Verifiable] public static class C
        {
            public static int Make(bool flag)
            {
                Spec.Ensures<int>(r => {{ensures}}, "The claim.");
                return new P(1, flag).B;
            }
        }
        """);

    [Theory]
    [InlineData("A = flag ? (x = 10) : 0; B = x;", "r == 10")]
    [InlineData("A = flag ? 0 : (x = 10); B = x;", "r == 1")]
    [InlineData("A = flag && (x = 10) > 0 ? 1 : 0; B = x;", "r == 10")]
    [InlineData("A = flag || (x = 10) > 0 ? 1 : 0; B = x;", "r == 10")]
    [InlineData("A = flag ? x++ : 0; B = x;", "r == 1")]
    public async Task AWriteOnOnePathIsNotAssumedOnTheOther(string ctorBody, string ensures)
    {
        var diags = await RunCtor(ctorBody, ensures);
        Assert.True(diags.Any(d => d.Id == "VER102" && d.GetMessage().Contains("The claim.")), Show(diags));
    }

    [Theory]
    [InlineData("A = flag ? (x = 10) : 0; B = x;", "r == (flag ? 10 : 1)")]
    [InlineData("A = flag ? 0 : (x = 10); B = x;", "r == (flag ? 1 : 10)")]
    [InlineData("A = flag && (x = 10) > 0 ? 1 : 0; B = x;", "r == (flag ? 10 : 1)")]
    [InlineData("A = flag || (x = 10) > 0 ? 1 : 0; B = x;", "r == (flag ? 1 : 10)")]
    [InlineData("A = flag ? (x = 10) : (x = 20); B = x;", "r == (flag ? 10 : 20)")]
    [InlineData("A = flag ? x++ : 0; B = x;", "r == (flag ? 2 : 1)")]
    public async Task AWriteOnOnePathIsModelledExactly(string ctorBody, string ensures)
    {
        var diags = await RunCtor(ctorBody, ensures);
        Assert.False(diags.Any(d => d.Severity == DiagnosticSeverity.Error || d.Id is "AD0001" or "VER101"), Show(diags));
    }

    [Fact]
    public async Task AConstructorThatAssignsAConditionalIsNotAssumedToLeaveTheFieldAlone()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public readonly record struct Q
            {
                public Q(bool flag)
                {
                    Spec.Ensures(A == 0, "The claim.");
                    A = flag ? 10 : 20;
                }
                public int A { get; }
            }
            """);
        Assert.True(diags.Any(d => d.Id == "VER102" && d.GetMessage().Contains("The claim.")), Show(diags));
    }
}
