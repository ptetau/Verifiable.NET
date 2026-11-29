using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #151: a write through a reference changes every variable it may refer to. <c>ref readonly</c> locals are
/// refused like <c>ref</c> locals, a <c>ref</c> conditional writes the variable its condition picks, and a callee's
/// <c>out</c>/<c>ref</c> argument holds an unknown value after the call.
/// </summary>
public class RefAliasingTests
{
    private static async Task<Diagnostic[]> Run(string source) =>
        (await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableSmtAnalyzer(), new VerifiableGatekeeperAnalyzer())).ToArray();

    private static void AssertNoErrors(Diagnostic[] diags) =>
        Assert.DoesNotContain(diags, d => d.Id == "AD0001" || d.Severity == DiagnosticSeverity.Error);

    private static async Task<Diagnostic[]> RunBody(string returnType, string ensures, string body, string extra = "") => await Run($$"""
        using System;
        using Verifiable.Contracts;
        [Verifiable] public static class C
        {
            {{extra}}
            public static {{returnType}} Run(bool flag, int n)
            {
                Spec.Requires(n >= 0 && n <= 10, "Small.");
                Spec.Ensures<{{returnType}}>(r => {{ensures}}, "The claim.");
                {{body}}
            }
        }
        """);

    [Fact]
    public async Task ARefReadonlyLocalIsRefused()
    {
        var diags = await RunBody("int", "r == 1", "var x = 1; ref readonly int alias = ref x; x = 2; return alias;");
        Assert.Contains(diags, d => d.Id == "VER001" && d.GetMessage().Contains("ref readonly local 'alias'"));
    }

    [Theory]
    [InlineData("r == 0", "var x = 0; var y = 0; (flag ? ref x : ref y) = 42; return x;")]
    [InlineData("r == 0", "var x = 0; var y = 0; (flag ? ref y : ref x) = 42; return x;")]
    [InlineData("r == 0", "var x = 0; var y = 0; (flag ? ref x : ref y)++; return x;")]
    [InlineData("r == 0", "var x = 0; var y = 0; var z = 0; (flag ? ref x : ref (n > 5 ? ref y : ref z)) = 42; return y;")]
    public async Task AWriteThroughARefConditionalChangesTheVariableItPicks(string ensures, string body)
    {
        var diags = await RunBody("int", ensures, body);
        Assert.Contains(diags, d => d.Id == "VER102");
    }

    [Theory]
    [InlineData("r == (flag ? 42 : 0)", "var x = 0; var y = 0; (flag ? ref x : ref y) = 42; return x;")]
    [InlineData("r == (flag ? 0 : 42)", "var x = 0; var y = 0; (flag ? ref x : ref y) = 42; return y;")]
    [InlineData("r == 42", "var x = 0; var y = 0; var z = 0; (flag ? ref x : ref (n > 5 ? ref y : ref z)) = 42; return x + y + z;")]
    [InlineData("r == 1", "var x = 0; var y = 0; (flag ? ref x : ref y) += 1; return x + y;")]
    public async Task AWriteThroughARefConditionalIsModelledExactly(string ensures, string body)
    {
        AssertNoErrors(await RunBody("int", ensures, body));
    }

    [Fact]
    public async Task ALoopThatWritesThroughARefConditionalForgetsBothVariables()
    {
        var diags = await RunBody("int", "r == 0", """
            var x = 0;
            var y = 0;
            for (var i = 0; i < n; i++)
            {
                Spec.LoopInvariant(i >= 0 && i <= n, "Counts up.");
                Spec.Decreases(n - i, "i moves toward n.");
                (flag ? ref y : ref x) = 7;
            }
            return x;
            """);
        Assert.Contains(diags, d => d.Id == "VER102");
    }

    [Theory]
    [InlineData("var rem = 5; _ = Math.DivRem(10, 3, out rem); return rem;", "r == 5")]
    [InlineData("var high = 5; _ = Split(42, out high); return high;", "r == 5")]
    [InlineData("var c = n; _ = Bump(ref c); return c;", "r == n")]
    public async Task AnOutOrRefArgumentIsUnknownAfterTheCall(string body, string ensures)
    {
        var diags = await RunBody("int", ensures, body, Axioms);
        Assert.Contains(diags, d => d.Id == "VER102" && d.GetMessage().Contains("The claim."));
    }

    [Fact]
    public async Task TheCallsResultIsStillKnown()
    {
        AssertNoErrors(await RunBody("int", "r == 2", "var high = 0; var low = Split(42, out high); return low;", Axioms));
    }

    private const string Axioms = """
        [PureAxiom]
        public static int Split(int value, out int high)
        {
            Spec.Requires(value >= 0 && value <= 100, "Small values.");
            Spec.Ensures<int>(r => r == value % 10, "The low digit.");
            high = value / 10;
            return value % 10;
        }

        [PureAxiom]
        public static int Bump(ref int counter)
        {
            Spec.Ensures<int>(r => r == 0, "Always zero.");
            counter = counter + 1;
            return 0;
        }
        """;
}
