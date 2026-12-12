using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Verifiable.Core;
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

/// <summary>
/// Issue #311: the scaled tick count is checked and read back from the unrounded double <c>p</c>, without
/// <c>fp.roundToIntegral</c>. These are the facts that make that the same as rounding first (<c>L = 2^63</c>); each is
/// asked of Z3 for every double.
/// </summary>
public class TimeSpanScaleEncodingTests
{
    private const string Limit = "(fp #b0 #b10000111110 #b0000000000000000000000000000000000000000000000000000)";

    private const string AnyDouble = $"""
        (declare-const p Float64)
        (define-fun L () Float64 {Limit})
        (define-fun rnd () Float64 (fp.roundToIntegral RNE p))
        (define-fun inRange () Bool (and (fp.leq p L) (fp.geq p (fp.neg L))))

        """;

    public static TheoryData<string, string> Facts => new()
    {
        // The overflow check: round(p) is a number in [-L, L] exactly when p is in [-L, L].
        { "range", "(assert (not (= (and (not (fp.isNaN rnd)) (fp.leq rnd L) (fp.geq rnd (fp.neg L))) inRange)))" },
        // TimeSpan.MaxValue: within the range, round(p) is L exactly when p is.
        { "max", "(assert inRange)\n(assert (not (= (fp.eq rnd L) (fp.eq p L))))" },
        // Every other value in the range rounds to an integer that fits a long...
        { "fits", "(assert inRange)\n(assert (not (fp.eq p L)))\n(assert (not (and (fp.eq rnd (fp.roundToIntegral RTZ rnd)) (fp.geq rnd (fp.neg L)) (fp.lt rnd L))))" },
        // ...which is what fp.to_sbv with RNE gives (to nearest, ties to even, as Math.Round).
        { "to_sbv", "(assert inRange)\n(assert (not (fp.eq p L)))\n(assert (not (= ((_ fp.to_sbv 64) RNE p) ((_ fp.to_sbv 64) RTZ rnd))))" },
    };

    [Theory]
    [MemberData(nameof(Facts))]
    public void RoundingFirst_ChangesNothing(string name, string negatedFact)
    {
        var result = Z3SolverRunner.Execute(AnyDouble + negatedFact, rlimit: 100_000_000);
        Assert.True(result.Status == SmtStatus.Unsat, $"{name}: {result.Status} {result.ErrorMessage}");
    }

    [Fact]
    public void ALongAsADouble_IsWithinTheLimit()
    {
        var result = Z3SolverRunner.Execute(
            $"(declare-const b (_ BitVec 64))\n(define-fun d () Float64 ((_ to_fp 11 53) RNE b))\n(assert (not (and (fp.leq d {Limit}) (fp.geq d (fp.neg {Limit})))))");
        Assert.Equal(SmtStatus.Unsat, result.Status);
    }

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

    /// <summary>Symbolic ticks and factor: Z3 used to give up on these (VER103); now it finds the overflow.</summary>
    [Theory]
    [InlineData("*")]
    [InlineData("/")]
    public async Task ScalingBySymbolicFactor_GetsACounterexample(string op)
    {
        var diags = await Analyze($"public static TimeSpan M(TimeSpan t, double f) {{ Spec.Requires(!double.IsNaN(f)); return t {op} f; }}");
        Assert.Contains(diags, d => d.Id == "VER102" && d.GetMessage().Contains("outside the TimeSpan range"));
        Assert.DoesNotContain(diags, d => d.Id == "VER103");
    }

    [Theory]
    [InlineData("f >= 0.0 && f <= 1000.0", "*")]
    [InlineData("f >= 1.0 && f <= 1000.0", "/")]
    public async Task ScalingBoundedInputs_IsProved(string factorBounds, string op)
    {
        var diags = await Analyze(
            $"public static TimeSpan M(TimeSpan t, double f) {{ Spec.Requires(t.Ticks >= -1000000000000L && t.Ticks <= 1000000000000L && {factorBounds}); return t {op} f; }}");
        Assert.True(diags.All(d => d.Severity != DiagnosticSeverity.Error), Show(diags));
    }
}
