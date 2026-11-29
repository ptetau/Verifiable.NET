using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #151: named arguments are evaluated in the order they are written and bound to parameters by name, for
/// methods, constructors and the framework calls the prover models.
/// </summary>
public class NamedArgumentTests
{
    private static async Task<Diagnostic[]> Run(string source) =>
        (await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableSmtAnalyzer(), new VerifiableGatekeeperAnalyzer())).ToArray();

    private static string Show(Diagnostic[] diags) => string.Join("\n", diags.Select(d => $"{d.Id}: {d.GetMessage()}"));

    private static Task<Diagnostic[]> RunBody(string type, string ensures, string body) => Run($$"""
        using System;
        using System.Collections.Immutable;
        using Verifiable.Contracts;
        [Verifiable] public readonly record struct P
        {
            public P(int a, int b)
            {
                Spec.Requires(a >= 0 && a <= 100 && b >= 0 && b <= 100, "Small.");
                A = a;
                B = b;
            }
            public int A { get; }
            public int B { get; }
        }
        [Verifiable] public static class C
        {
            public static int Sub(int a, int b)
            {
                Spec.Requires(a >= 0 && a <= 100 && b >= 0 && b <= 100, "Small.");
                Spec.Ensures<int>(r => r == a - b, "Subtracts.");
                return a - b;
            }

            public static {{type}} Run(int x)
            {
                Spec.Requires(x >= 0 && x <= 10, "Small.");
                Spec.Ensures<{{type}}>(r => {{ensures}}, "The claim.");
                {{body}}
            }
        }
        """);

    [Theory]
    [InlineData("bool", "r", "return new DateOnly(year: 2024, day: 1, month: 2) == new DateOnly(2024, 2, 1);")]
    [InlineData("bool", "r", "return new DateTime(year: 2024, day: 1, month: 2) == new DateTime(2024, 2, 1);")]
    [InlineData("bool", "r", "return new TimeSpan(seconds: 3, hours: 1, minutes: 2) == new TimeSpan(1, 2, 3);")]
    [InlineData("string", "r == \"A-B\"", "return string.Join(\"-\", ImmutableArray.Create(item2: \"B\", item1: \"A\"));")]
    [InlineData("int", "r == 2", "return ImmutableArray.Create(item2: 2, item1: 1)[1];")]
    [InlineData("int", "r == 1", "var y = x; return Sub(b: y++, a: y);")]
    [InlineData("int", "r == x + 1", "var y = x; return new P(b: y++, a: y).A;")]
    [InlineData("int", "r == x", "var y = x; return new P(b: y++, a: y).B;")]
    public async Task NamedArgumentsBindByName(string type, string ensures, string body)
    {
        var diags = await RunBody(type, ensures, body);
        Assert.False(diags.Any(d => d.Severity == DiagnosticSeverity.Error || d.Id is "AD0001" or "VER101"), Show(diags));
    }

    [Theory]
    [InlineData("bool", "r", "return new DateOnly(year: 2024, day: 1, month: 2) == new DateOnly(2024, 1, 2);")]
    [InlineData("bool", "r", "return new TimeSpan(seconds: 3, hours: 1, minutes: 2) == new TimeSpan(3, 1, 2);")]
    [InlineData("string", "r == \"B-A\"", "return string.Join(\"-\", ImmutableArray.Create(item2: \"B\", item1: \"A\"));")]
    [InlineData("int", "r == -1", "var y = x; return Sub(b: y++, a: y);")]
    [InlineData("int", "r == x", "var y = x; return new P(b: y++, a: y).A;")]
    public async Task NamedArgumentsAreNotReadByPosition(string type, string ensures, string body)
    {
        var diags = await RunBody(type, ensures, body);
        Assert.True(diags.Any(d => d.Id == "VER102" && d.GetMessage().Contains("The claim.")), Show(diags));
    }

    [Fact]
    public async Task ReorderedNamedArgumentsThatWriteAreRefusedWhereTheyAreReadByParameter()
    {
        var diags = await RunBody("bool", "r", "var s = x; return new TimeSpan(seconds: s++, hours: 0, minutes: s) == new TimeSpan(0, x + 1, x);");
        Assert.True(diags.Any(d => d.Id == "VER101" && d.GetMessage().Contains("Named arguments")), Show(diags));
    }
}
