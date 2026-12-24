using Microsoft.CodeAnalysis;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #366: <c>Value</c>'s <c>private init</c> checks nothing, so every hand-written write of it in the alias's own parts is
/// <c>VER008</c>, in code proved or not. The corpus program <c>alias-value-written-by-own-constructor</c> runs one.
/// </summary>
public class AliasValueWriteTests
{
    private static string Alias(string members, string attributes = "", string underlying = "int", string rule = "v > 0") => $$"""
        using Verifiable.Contracts;
        {{attributes}}
        [TypeAlias<{{underlying}}>("A rule.")]
        public readonly partial record struct N
        {
            public static bool IsValid({{underlying}} v) => {{rule}};
            {{members}}
        }
        """;

    [Theory]
    [InlineData("public N(bool b) : this(1) { Value = -1; }")]
    [InlineData("public N(bool b) : this(1) { this.Value = -1; }")]
    [InlineData("public N(bool b) : this(1) { Value += -5; }")]
    [InlineData("public N(bool b) : this(1) { Value--; }")]
    [InlineData("public N(bool b) : this(1) { int other; (Value, other) = (-1, 0); }")]
    [InlineData("public int Other { get => 0; init => Value = value; }")]
    [InlineData("public N Changed() => this with { Value = -1 };")]
    [InlineData("public static N Made() => new N(1) { Value = -1 };")]
    [InlineData("public static class Nested { public static N Made(N n) => n with { Value = -1 }; }")]
    [InlineData("[Unverifiable] public N Changed() => this with { Value = -1 };")]
    public async Task AWriteOfValue_IsRefused(string members) => await AssertRefused(Alias(members));

    [Theory]
    [InlineData("[Unverifiable]")]
    [InlineData("[assembly: Verifiable]")]
    [InlineData("[VerifiableCandidate]")] // The generated `[Verifiable]` on the struct wins.
    public async Task AWriteOfValue_IsRefusedInEveryScope(string attribute) =>
        await AssertRefused(Alias("public N(bool b) : this(1) { Value = -1; }", attribute));

    /// <summary>
    /// As every rule in <c>[VerifiableCandidate]</c> code, which never breaks the build. The generated part marks the alias
    /// struct itself <c>[Verifiable]</c>, so only a member or a nested type of it can be a candidate.
    /// </summary>
    [Theory]
    [InlineData("[VerifiableCandidate] public N Changed() => this with { Value = -1 };")]
    [InlineData("[VerifiableCandidate] public static class Nested { public static N Made(N n) => n with { Value = -1 }; }")]
    public async Task AWriteOfValueInCandidateCode_IsAWarning(string members)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(Alias(members), new InboundBoundaryAnalyzer());

        Assert.Equal(DiagnosticSeverity.Warning, Assert.Single(diags, d => d.Id is "VER008").Severity);
    }

    [Fact]
    public async Task ACoalescingWrite_IsRefused() =>
        await AssertRefused(Alias("public N(bool b) : this(\"a\") { Value ??= \"\"; }", underlying: "string", rule: "v.Length > 0"));

    [Theory]
    [InlineData("public int Twice() => Value * 2;")]
    [InlineData("public N(bool b) : this(1) { var copy = Value; (copy, _) = (Value, 0); }")]
    [InlineData("public N Changed() => new N(Value + 1);")]
    public async Task AReadOfValue_IsNotRefused(string members)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(Alias(members), new InboundBoundaryAnalyzer());

        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    /// <summary>An auto-property is not passed by reference, and the backing field cannot be named: the compiler's errors.</summary>
    [Fact]
    public async Task ARefToValue_DoesNotCompile()
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(
            Alias("public N(bool b) : this(1) { Set(ref Value); } private static void Set(ref int v) => v = -1;"), new InboundBoundaryAnalyzer());

        Assert.Contains(diags, d => d.Id is "CS0206");
    }

    private static async Task AssertRefused(string source)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(source, new InboundBoundaryAnalyzer()).ConfigureAwait(true);

        Assert.DoesNotContain(diags, d => d.Id is "AD0001" || (d.Id.StartsWith("CS", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error));
        Assert.Contains(diags, d => d.Id is "VER008" && d.Severity == DiagnosticSeverity.Error);
    }
}
