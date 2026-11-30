using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #194: <c>System.Half</c> was refused (VER006, no model). It is IEEE binary16 now (Z3's <c>Float16</c>):
/// <c>+ - * /</c> round once to nearest-even, <c>%</c> is exact, comparisons are IEEE, conversions round once and
/// overflow to infinity at 65520, checked conversions to integers throw out of range. scripts/probes/HalfModel checks
/// each fact against the runtimes.
/// </summary>
public class HalfModelTests
{
    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string methods) =>
        await AnalyzerTestHarness.AnalyzeAsync(
            "using System;\nusing Verifiable.Contracts;\n" + $$"""
            public sealed record Reading(Half Value);

            [Verifiable]
            public static class H
            {
                {{methods}}
            }
            """,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());

    private static async Task AssertProvedAsync(string methods)
    {
        var diags = await AnalyzeAsync(methods);
        Assert.True(diags.All(d => d.Severity != DiagnosticSeverity.Error && d.Id != "AD0001"),
            string.Join("\n", diags.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => $"{d.Id}: {d.GetMessage()}")));
    }

    private static async Task AssertRefutedAsync(string methods, string message)
    {
        var diags = await AnalyzeAsync(methods);
        Assert.DoesNotContain(diags, d => d.Id is "VER101" or "VER103" or "VER006" or "AD0001");
        Assert.True(diags.Any(d => d.Id == "VER102" && d.GetMessage().Contains(message, System.StringComparison.Ordinal)),
            string.Join("\n", diags.Select(d => $"{d.Id}: {d.GetMessage()}")));
    }

    private static async Task AssertRefusedAsync(string methods, string id, string message)
    {
        var diags = await AnalyzeAsync(methods);
        Assert.True(diags.Any(d => d.Id == id && d.GetMessage().Contains(message, System.StringComparison.Ordinal)),
            string.Join("\n", diags.Select(d => $"{d.Id}: {d.GetMessage()}")));
    }

    [Fact]
    public async Task Arithmetic_RoundsToBinary16()
    {
        await AssertProvedAsync("""
            public static Half Sum() { Spec.Ensures<Half>(r => r == (Half)3f, "1 + 2 is 3"); return (Half)1f + (Half)2f; }
            public static Half Tie() { Spec.Ensures<Half>(r => r == (Half)2048f, "2048 + 1 is a tie, to even"); return (Half)2048f + (Half)1f; }
            public static Half TieUp() { Spec.Ensures<Half>(r => r == (Half)2052f, "2050 + 1 rounds to 2052"); return (Half)2050f + (Half)1f; }
            public static Half Third() { Spec.Ensures<Half>(r => r == (Half)0.333251953125f, "1 / 3"); return (Half)1f / (Half)3f; }
            """);
        await AssertRefutedAsync("""
            public static Half Tie() { Spec.Ensures<Half>(r => r > (Half)2048f, "exact"); return (Half)2048f + (Half)1f; }
            """, "exact");
    }

    [Fact]
    public async Task Overflow_GivesInfinity_AndNaNIsNotItself()
    {
        await AssertProvedAsync("""
            public static Half Over() { Spec.Ensures<Half>(r => r > (Half)65504f && r == r + (Half)1f, "infinity"); return (Half)65504f + (Half)16f; }
            public static Half Under() { Spec.Ensures<Half>(r => r == (Half)65504f, "below the tie"); return (Half)65504f + (Half)15f; }
            public static bool Self(Half x) { Spec.Ensures<bool>(r => r, "Equals is reflexive"); return x.Equals(x); }
            """);
        await AssertRefutedAsync("""
            public static bool Self(Half x) { Spec.Ensures<bool>(r => r, "reflexive"); return x == x; }
            """, "reflexive");
    }

    [Fact]
    public async Task Gatekeeper_AcceptsHalf_AndRefusesTheMembersWithNoModel()
    {
        await AssertProvedAsync("""
            public static Half Id(Half h) => h;
            public static Reading Wrap(Half h) => new Reading(h);
            """);
        await AssertRefusedAsync("public static bool N(Half h) => Half.IsNaN(h);", "VER006", "IsNaN");
        await AssertRefusedAsync("public static Half M() => Half.MaxValue;", "VER006", "MaxValue");
        await AssertRefusedAsync("public static Half R(Half h) => Half.Round(h);", "VER006", "Round");
    }

    [Fact]
    public async Task FromDouble_RoundsOnce_NotThroughFloat()
    {
        await AssertProvedAsync("""
            public static Half Above() { Spec.Ensures<Half>(r => r == (Half)1.0009765625, "rounded up"); return (Half)1.0004882812500004; }
            public static Half Tie() { Spec.Ensures<Half>(r => r == (Half)1f, "to even"); return (Half)1.00048828125; }
            public static Half Big() { Spec.Ensures<Half>(r => r > (Half)65504f, "infinity"); return (Half)65520.0; }
            public static Half Below() { Spec.Ensures<Half>(r => r == (Half)65504f, "65504"); return (Half)65519.99; }
            """);
        await AssertRefutedAsync("""
            public static bool Same(double d) { Spec.Requires(d >= 1.0 && d <= 2.0, "p"); Spec.Ensures<bool>(r => r, "same"); return (Half)d == (Half)(float)d; }
            """, "same");
    }

    [Fact]
    public async Task FromIntegers_RoundAndOverflowToInfinity()
    {
        await AssertProvedAsync("""
            public static Half A() { Spec.Ensures<Half>(r => r == (Half)2048f, "2049 rounds to even"); return (Half)2049; }
            public static Half B() { Spec.Ensures<Half>(r => r > (Half)65504f, "infinity"); return (Half)65520; }
            public static Half C() { Spec.Ensures<Half>(r => r > (Half)65504f, "infinity"); return (Half)ulong.MaxValue; }
            public static Half D() { Spec.Ensures<Half>(r => r < (Half)(-65504f), "minus infinity"); return (Half)int.MinValue; }
            public static Half E(byte b) { Spec.Ensures<Half>(r => r >= (Half)0f && r <= (Half)255f, "a byte"); return b; }
            public static Half F(char c) { Spec.Ensures<Half>(r => r >= (Half)0f, "not negative, maybe infinite"); return (Half)c; }
            public static Half K(long n) { Spec.Requires(n >= -2048 && n <= 2048, "p"); Spec.Ensures<Half>(r => r >= (Half)(-2048f) && r <= (Half)2048f, "in range"); return (Half)n; }
            """);
        await AssertRefutedAsync("""
            public static Half F(char c) { Spec.Ensures<Half>(r => r <= (Half)65504f, "finite"); return (Half)c; }
            """, "finite");
    }

    [Fact]
    public async Task ToIntegers_Truncate_AndTheCheckedFormThrows()
    {
        await AssertProvedAsync("""
            public static int A() { Spec.Ensures<int>(r => r == -2, "toward zero"); return (int)(Half)(-2.75f); }
            public static int B(Half h) { Spec.Requires(h > (Half)(-1f) && h < (Half)256f, "p"); Spec.Ensures<int>(r => r >= 0 && r <= 255, "a byte"); return checked((byte)h); }
            public static long C(Half h) { Spec.Requires(h == h && h > (Half)(-65505f) && h < (Half)65505f, "finite"); return checked((long)h); }
            """);
        await AssertRefutedAsync("public static int D(Half h) { Spec.Requires(!(h > (Half)100f) && !(h < (Half)(-100f)), \"p\"); return checked((int)h); }", "Overflow");
        await AssertRefutedAsync("public static int E(Half h) { Spec.Requires(h < (Half)256f && h > (Half)(-2f), \"p\"); return checked((byte)h); }", "Overflow");
        await AssertRefutedAsync("public static ushort F(Half h) { Spec.Requires(h >= (Half)0f, \"p\"); return checked((ushort)h); }", "Overflow");
        // Unchecked out of range: unspecified, so no value is proved.
        await AssertRefutedAsync("public static int G() { Spec.Ensures<int>(r => r == 0, \"zero\"); return (int)((Half)0f / (Half)0f); }", "zero");
    }

    [Fact]
    public async Task Decimal_InBothDirections()
    {
        await AssertProvedAsync("""
            public static Half A() { Spec.Ensures<Half>(r => r == (Half)1.5f, "exact"); return (Half)1.5m; }
            public static Half B(decimal m) { Spec.Requires(m >= 0m && m <= 1000m, "p"); Spec.Ensures<Half>(r => r >= (Half)0f && r <= (Half)1000f, "in range"); return (Half)m; }
            public static decimal C() { Spec.Ensures<decimal>(r => r >= 1.49m && r <= 1.51m, "close"); return (decimal)(Half)1.5f; }
            public static Half G() { Spec.Ensures<Half>(r => r == (Half)0.1, "as from double"); return (Half)0.1m; }
            public static Half D() { Spec.Ensures<Half>(r => r > (Half)65504f, "infinity"); return (Half)decimal.MaxValue; }
            """);
        await AssertRefutedAsync("public static decimal E(Half h) { Spec.Requires(h > (Half)0f, \"p\"); return (decimal)h; }", "Overflow");
        await AssertRefutedAsync("""
            public static Half F() { Spec.Ensures<Half>(r => r > (Half)0f, "positive"); return (Half)1e-8m; }
            """, "positive");
    }

    [Fact]
    public async Task Remainder_IsExact_WithTheDividendsSign()
    {
        await AssertProvedAsync("""
            public static Half A(Half h) { Spec.Requires(h >= (Half)0f && h <= (Half)1000f, "p"); Spec.Ensures<Half>(r => r >= (Half)0f && r < (Half)3f, "in [0, 3)"); return h % (Half)3f; }
            public static Half B(Half h) { Spec.Ensures<Half>(r => r != r, "NaN"); return h % (Half)0f; }
            """);
        await AssertRefutedAsync("""
            public static Half C(Half h) { Spec.Requires(h >= (Half)(-10f) && h <= (Half)10f, "p"); Spec.Ensures<Half>(r => r >= (Half)0f, "not negative"); return h % (Half)3f; }
            """, "not negative");
    }

    [Fact]
    public async Task IncrementAndCompoundAssignment_RoundLikeAddition()
    {
        await AssertProvedAsync("""
            public static Half A() { var h = (Half)2048f; h++; Spec.Ensures<Half>(r => r == (Half)2048f, "stalls"); return h; }
            public static Half B() { var h = (Half)1f; h--; Spec.Ensures<Half>(r => r == (Half)0f, "zero"); return h; }
            public static Half C(Half h) { Spec.Requires(h == (Half)1f, "p"); h += (Half)0.5f; Spec.Ensures<Half>(r => r == (Half)1.5f, "sum"); return h; }
            public static Half D(Half h) { Spec.Ensures<Half>(r => r == h || r != r, "plus is the identity"); return +h; }
            public static Half E() { Spec.Ensures<Half>(r => (Half)1f / r < (Half)0f, "minus zero"); return -(Half)0f; }
            """);
        await AssertRefutedAsync("""
            public static Half F(Half h) { Spec.Requires(h >= (Half)0f && h < (Half)60000f, "p"); var g = h; g++; Spec.Ensures<Half>(r => r > h, "grows"); return g; }
            """, "grows");
    }

    [Fact]
    public async Task RecordsCompareTheirHalfFieldsWithEquals_AndCompareToOrdersNaNFirst()
    {
        await AssertProvedAsync("""
            public static bool A() { Spec.Ensures<bool>(r => r, "-0 equals +0"); return new Reading((Half)(-0.0)) == new Reading((Half)0f); }
            public static bool B(Half h) { Spec.Ensures<bool>(r => r, "NaN equals NaN"); return new Reading(h) == new Reading(h); }
            public static int C(Half a, Half b) { Spec.Requires(a < b, "p"); Spec.Ensures<int>(r => r == -1, "below"); return a.CompareTo(b); }
            public static int D(Half a) { Spec.Requires(a != a, "NaN"); Spec.Ensures<int>(r => r == -1, "NaN is below"); return a.CompareTo((Half)0f); }
            """);
    }

    [Fact]
    public async Task Int128AndUInt128_ConvertWithHalf()
    {
        await AssertProvedAsync("""
            public static Half A() { Spec.Ensures<Half>(r => r > (Half)65504f, "infinity"); return (Half)Int128.MaxValue; }
            public static Half B() { Spec.Ensures<Half>(r => r < (Half)(-65504f), "minus infinity"); return (Half)Int128.MinValue; }
            public static Half C(Int128 x) { Spec.Requires(x >= 0 && x <= 2048, "p"); Spec.Ensures<Half>(r => r >= (Half)0f && r <= (Half)2048f, "in range"); return (Half)x; }
            public static Half D() { Spec.Ensures<Half>(r => r == (Half)2048f, "a tie, to even"); return (Half)(UInt128)2049; }
            public static Int128 E() { Spec.Ensures<Int128>(r => r == -2, "toward zero"); return (Int128)(Half)(-2.5f); }
            public static Int128 F() { Spec.Ensures<Int128>(r => r == Int128.MaxValue, "saturates"); return (Int128)(Half)float.PositiveInfinity; }
            public static UInt128 G() { Spec.Ensures<UInt128>(r => r == 0, "NaN is 0"); return (UInt128)((Half)0f / (Half)0f); }
            public static UInt128 H2(Half h) { Spec.Requires(h >= (Half)0f && h <= (Half)65504f, "p"); Spec.Ensures<UInt128>(r => r <= 65504, "fits"); return checked((UInt128)h); }
            """);
        await AssertRefutedAsync("public static UInt128 I(Half h) { Spec.Requires(h > (Half)(-1f) && h < (Half)10f, \"p\"); return checked((UInt128)h); }", "Overflow");
        await AssertRefutedAsync("public static Int128 J(Half h) { Spec.Requires(!(h < (Half)0f), \"p\"); return checked((Int128)h); }", "Overflow");
        await AssertRefutedAsync("""
            public static Half K(Int128 x) { Spec.Requires(x >= 0, "p"); Spec.Ensures<Half>(r => r <= (Half)65504f, "finite"); return (Half)x; }
            """, "finite");
    }

    [Fact]
    public async Task NintAndNuint_ConvertWithHalf_AtBothWidths()
    {
        await AssertProvedAsync("""
            public static Half A(nint n) { Spec.Requires(n >= -2048 && n <= 2048, "p"); Spec.Ensures<Half>(r => r >= (Half)(-2048f) && r <= (Half)2048f, "in range"); return (Half)n; }
            public static nint B() { Spec.Ensures<nint>(r => r == -2, "toward zero"); return (nint)(Half)(-2.5f); }
            public static nuint C(Half h) { Spec.Requires(h > (Half)(-1f) && h <= (Half)65504f, "p"); Spec.Ensures<nuint>(r => r <= 65504, "fits"); return checked((nuint)h); }
            public static nint D(Half h) { Spec.Requires(h == h && h >= (Half)(-65504f) && h <= (Half)65504f, "finite"); return checked((nint)h); }
            """);
        await AssertRefutedAsync("public static nuint E(Half h) { Spec.Requires(h < (Half)10f, \"p\"); return checked((nuint)h); }", "Overflow");
        await AssertRefutedAsync("""
            public static Half F(nuint n) { Spec.Ensures<Half>(r => r <= (Half)65504f, "finite"); return (Half)n; }
            """, "finite");
    }
}
