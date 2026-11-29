using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #131 (found by the BCL manifest, A1): <c>TimeSpan * double</c>, <c>double * TimeSpan</c> and <c>TimeSpan / double</c> throw
/// <c>ArgumentException</c> for a NaN factor and <c>OverflowException</c> when the rounded tick count leaves the range of a long.
/// </summary>
public class TimeSpanScaleTests
{
    private static async Task<Diagnostic[]> Analyze(string body)
    {
        var source = $$"""
            using System;
            using Verifiable.Contracts;
            namespace Sample;

            [Verifiable]
            public static class C
            {
                {{body}}
            }
            """;
        return (await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer())).ToArray();
    }

    private static string Show(Diagnostic[] d) => string.Join("\n", d.Select(x => $"{x.Id}: {x.GetMessage()}"));

    [Theory]
    [InlineData("public static TimeSpan M() => TimeSpan.MaxValue * 2.0;")]
    [InlineData("public static TimeSpan M() => 2.0 * TimeSpan.MaxValue;")]
    [InlineData("public static TimeSpan M() => TimeSpan.MaxValue / 0.5;")]
    [InlineData("public static TimeSpan M() => TimeSpan.FromTicks(1) / 0.0;")]
    [InlineData("public static TimeSpan M() => TimeSpan.FromTicks(1) * double.NaN;")]
    [InlineData("public static TimeSpan M(TimeSpan t, double f) => t * f;")]
    [InlineData("public static TimeSpan M(TimeSpan t, double f) { Spec.Requires(!double.IsNaN(f)); return t / f; }")]
    public async Task ScalingThatCanThrow_IsRejected(string member)
    {
        var diags = await Analyze(member);
        Assert.Contains(diags, d => d.Id is "VER102" or "VER103" && d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("public static TimeSpan M() => TimeSpan.FromHours(1) * 2.0;")]
    [InlineData("public static TimeSpan M() => 0.5 * TimeSpan.FromHours(1);")]
    [InlineData("public static TimeSpan M() => TimeSpan.FromHours(1) / 4.0;")]
    [InlineData("public static TimeSpan M() => TimeSpan.MaxValue * 1.0;")]
    public async Task ScalingThatFits_IsAccepted(string member)
    {
        var diags = await Analyze(member);
        Assert.True(diags.All(d => d.Severity != DiagnosticSeverity.Error), Show(diags));
    }

    [Theory]
    [InlineData("5L", "0.5", "*", "2L")]   // 2.5 rounds to even
    [InlineData("7L", "0.5", "*", "4L")]   // 3.5 rounds to even
    [InlineData("-7L", "0.5", "*", "-4L")]
    [InlineData("7L", "2.0", "/", "4L")]   // 3.5
    [InlineData("5L", "2.0", "/", "2L")]   // 2.5
    public async Task TheResult_IsTheRoundedTickCount(string ticks, string factor, string op, string expected)
    {
        var diags = await Analyze($"public static long M() {{ Spec.Ensures<long>(r => r == {expected}, \"Rounded to even.\"); return (new TimeSpan({ticks}) {op} {factor}).Ticks; }}");
        Assert.True(diags.All(d => d.Severity != DiagnosticSeverity.Error), Show(diags));
    }
}
