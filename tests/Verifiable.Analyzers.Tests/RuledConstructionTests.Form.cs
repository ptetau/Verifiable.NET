using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>#366, S4b: a type with a rule writes its constructor and ends it with the check, or the build fails.</summary>
public partial class RuledConstructionTests
{
    private const string PositiveRule = "[Invariant(\"n is positive.\")] public bool Ok => N > 0;";

    private static async Task<(DiagnosticSeverity Severity, string Message)[]> Form(string source)
    {
        var (_, compilation) = await Check("using Verifiable.Contracts;\n#nullable enable\n" + source).ConfigureAwait(false);
        var reported = await compilation.WithAnalyzers([new RuledFormAnalyzer()]).GetAnalyzerDiagnosticsAsync().ConfigureAwait(false);
        return [.. reported.Where(d => string.Equals(d.Id, "VER010", System.StringComparison.Ordinal)).Select(d => (d.Severity, d.GetMessage(CultureInfo.InvariantCulture)))];
    }

    // The open case of #366: a value handed on only as `object` was never held to its rule.
    [Theory]
    [InlineData("public Two(string s) { N = 0; }", "VER010 A value of `Two`")]
    [InlineData("public Two(string s) { N = 0; VerifiableEntry.Built(this); }", "VER102")]
    public async Task AValueHandedOnOnlyAsObject_CannotBreakItsRule(string constructor, string error)
    {
        var errors = await Errors($$"""
            using Verifiable.Contracts;
            [Verifiable] public sealed partial record Two { {{constructor}} public int N { get; } {{PositiveRule}} }
            [Verifiable] public static class Maker { public static object F() => new Two("x"); }
            """);
        Assert.Contains(error, errors, System.StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[Verifiable]", DiagnosticSeverity.Error)]
    [InlineData("[VerifiableCandidate]", DiagnosticSeverity.Warning)]
    public async Task ASkippedCheck_IsAnError_AndAWarningInACandidate(string mark, DiagnosticSeverity severity)
    {
        var reported = Assert.Single(await Form($"{mark} public sealed partial record Two(int N) {{ {PositiveRule} }}"));
        Assert.Equal(severity, reported.Severity);
        Assert.Contains("positional record", reported.Message, System.StringComparison.Ordinal);
    }

    // Decision 0005: only a member that a rule reads loses its setter.
    [Theory]
    [InlineData("public string? Note { get; init; }")]
    [InlineData("public System.Collections.Generic.List<int>? Seen { get; init; }")]
    public async Task AMemberNoRuleReads_IsNoError(string member)
    {
        var reported = await Form(
            $"[Verifiable] public sealed partial record Two {{ public Two(int n) {{ N = n; VerifiableEntry.Built(this); }} public int N {{ get; }} {member} {PositiveRule} }}");
        Assert.All(reported, d => Assert.Equal(DiagnosticSeverity.Info, d.Severity));
    }

    [Fact]
    public async Task AnErrorListsOnlyWhatRefuses()
    {
        var reported = Assert.Single(await Form(
            $"[Verifiable] public sealed partial record Two {{ public Two(int n) {{ N = n; }} public int N {{ get; }} public System.Collections.Generic.List<int>? Seen {{ get; }} {PositiveRule} }}"));
        Assert.Equal(DiagnosticSeverity.Error, reported.Severity);
        Assert.Contains("does not end with the check", reported.Message, System.StringComparison.Ordinal);
        Assert.DoesNotContain("`Seen`", reported.Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATypeThatIsNotPartial_IsToldToBePartial()
    {
        var reported = Assert.Single(await Form($"[Verifiable] public sealed record Two(int N) {{ {PositiveRule} }}"));
        Assert.Contains("`partial`", reported.Message, System.StringComparison.Ordinal);
    }
}
