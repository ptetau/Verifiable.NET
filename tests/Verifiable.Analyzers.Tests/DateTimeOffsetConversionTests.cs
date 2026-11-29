using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #131 (found by the BCL manifest, A1): <c>DateTimeOffset o = dateTime</c> takes the local time zone's offset and throws
/// <c>ArgumentOutOfRangeException</c> near the ends of the range in some zones. The model of <c>DateTime</c> has no kind and no zone,
/// so the lowerer refuses the conversion (VER101) instead of passing the ticks through as if they were a <c>DateTimeOffset</c>.
/// </summary>
public class DateTimeOffsetConversionTests
{
    private static async Task<Diagnostic[]> Analyze(string body) =>
        (await AnalyzerTestHarness.AnalyzeAsync($$"""
            using System;
            using Verifiable.Contracts;
            namespace Sample;
            [Verifiable]
            public static class C
            {
                {{body}}
            }
            """, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer())).ToArray();

    [Theory]
    [InlineData("public static DateTimeOffset M(DateTime d) { DateTimeOffset o = d; return o; }")]
    [InlineData("public static DateTimeOffset M() => DateTime.MinValue;")]
    [InlineData("public static bool M(DateTime d, DateTimeOffset o) => o == d;")]
    public async Task ConvertingADateTimeToADateTimeOffset_IsRefused(string member)
    {
        var diags = await Analyze(member);
        Assert.Contains(diags, d => d.Id == "VER101" && d.GetMessage().Contains("converts a DateTime to a DateTimeOffset"));
    }

    [Fact]
    public async Task ADateTimeOffsetBuiltFromTheEpoch_IsStillAccepted()
    {
        var diags = await Analyze("public static DateTimeOffset M() => DateTimeOffset.UnixEpoch.AddDays(1);");
        Assert.True(diags.All(d => d.Severity != DiagnosticSeverity.Error), string.Join("\n", diags.Select(d => d.GetMessage())));
    }
}
