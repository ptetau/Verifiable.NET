using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #149: numeric conversions and operations that throw were taken as total. A real converted to an enum skipped
/// the range check of its underlying type, <c>(decimal)d</c> was the identity (it throws past decimal.MaxValue), and
/// <c>Math.Sign(double)</c> ignored that it throws on NaN. Numeric types the prover has no model of (<c>nint</c>,
/// <c>nuint</c>, <c>Int128</c>, <c>UInt128</c>, <c>Half</c>, <c>BigInteger</c>) are refused with VER006.
/// </summary>
public class NumericConversionCheckTests
{
    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string source) =>
        await AnalyzerTestHarness.AnalyzeAsync(
            "using System;\nusing System.Numerics;\nusing Verifiable.Contracts;\n" + source,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());

    private static string Wrap(string methods) => $$"""
        public enum Level : byte { Low = 1, High = 2 }

        [Verifiable]
        public static class A
        {
            {{methods}}
        }
        """;

    private static async Task AssertProvedAsync(string methods)
    {
        var diags = await AnalyzeAsync(Wrap(methods));
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error || d.Id == "AD0001");
    }

    private static async Task AssertRefutedAsync(string methods, string message)
    {
        var diags = await AnalyzeAsync(Wrap(methods));
        Assert.DoesNotContain(diags, d => d.Id is "VER101" or "VER103" or "AD0001");
        Assert.Contains(diags, d => d.Id == "VER102" && d.GetMessage().Contains(message, System.StringComparison.Ordinal));
    }

    [Fact]
    public async Task DecimalToByteEnum_OutOfRange_Throws()
    {
        await AssertRefutedAsync("""
            public static Level F(decimal d) { Spec.Requires(d >= 0m, "p"); return (Level)d; }
            """, "Conversion of 'Decimal' to 'Level' must stay within target range");
    }

    [Fact]
    public async Task DecimalToByteEnum_InRange_IsProved()
    {
        await AssertProvedAsync("""
            public static Level F(decimal d) { Spec.Requires(d >= 0m && d <= 255m, "p"); return (Level)d; }
            """);
    }

    [Fact]
    public async Task CheckedDoubleToByteEnum_OutOfRange_Throws()
    {
        await AssertRefutedAsync("""
            public static Level F(double d) { Spec.Requires(d >= 0.0 && d <= 100000.0, "p"); return checked((Level)d); }
            """, "Conversion of 'Double' to 'Level' must stay within target range");
    }

    [Fact]
    public async Task UncheckedDoubleToByteEnum_OutOfRange_IsUnspecified()
    {
        // Out of range the result depends on the platform; it must not be taken as the value modulo 256.
        await AssertRefutedAsync("""
            public static Level F(double d)
            {
                Spec.Requires(d == 1000.0, "p");
                Spec.Ensures<Level>(r => r == (Level)232, "Modulo 256.");
                return (Level)d;
            }
            """, "Modulo 256.");
    }

    [Fact]
    public async Task DoubleToDecimal_BeyondDecimalMax_Throws()
    {
        await AssertRefutedAsync("""
            public static decimal F(double d) { Spec.Requires(d >= 0.0, "p"); return (decimal)d; }
            """, "Conversion of 'Double' to 'Decimal' must stay within decimal.MinValue..MaxValue");
    }

    [Fact]
    public async Task FloatToDecimal_BeyondDecimalMax_Throws()
    {
        await AssertRefutedAsync("""
            public static decimal F(float f) { Spec.Requires(f >= 0f, "p"); return (decimal)f; }
            """, "Conversion of 'Single' to 'Decimal'");
    }

    [Fact]
    public async Task DoubleToDecimal_Bounded_IsProved()
    {
        await AssertProvedAsync("""
            public static decimal F(double d)
            {
                Spec.Requires(d >= -1000000.0 && d <= 1000000.0, "p");
                return (decimal)d;
            }
            """);
    }

    [Fact]
    public async Task MathSignOfADouble_MayBeNaN_IsRefuted()
    {
        await AssertRefutedAsync("""
            public static int F(double d) { return Math.Sign(d); }
            """, "Math.Sign throws ArithmeticException when its argument is NaN");
    }

    [Fact]
    public async Task MathSignOfAConstantOrAnInteger_IsProved()
    {
        await AssertProvedAsync("""
            public static int F(int n) { Spec.Ensures<int>(r => r >= -1 && r <= 1, "A sign."); return Math.Sign((double)n); }
            public static int G() { Spec.Ensures<int>(r => r == 1, "Positive."); return Math.Sign(2.5); }
            public static int H(decimal m) { Spec.Ensures<int>(r => r >= -1 && r <= 1, "A sign."); return Math.Sign(m); }
            """);
    }

    [Theory]
    [InlineData("nint", "public static nint F(nint a) => a + 1;")]
    [InlineData("nuint", "public static nuint F(nuint a) => a - 1;")]
    [InlineData("System.Int128", "public static Int128 F(Int128 a) => a + 1;")]
    [InlineData("System.UInt128", "public static UInt128 F(UInt128 a) => a - 1;")]
    [InlineData("System.Half", "public static Half F(Half a) => a;")]
    [InlineData("System.Numerics.BigInteger", "public static BigInteger F(BigInteger a) => a + 1;")]
    [InlineData("nint", "public static int F(int a) { nint n = a; return (int)(n + 1); }")]
    [InlineData("System.Int128", "public static long F(long a) => (long)((Int128)a * 2);")]
    public async Task UnmodelledNumericType_IsRefused(string type, string method)
    {
        var diags = await AnalyzeAsync(Wrap(method));
        var refusals = diags.Where(d => d.Id == "VER006" && d.GetMessage().Contains($"`{type}`", System.StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(refusals);
        Assert.All(refusals, r => Assert.Equal(DiagnosticSeverity.Error, r.Severity));
        Assert.Contains("the prover has no model of it", refusals[0].GetMessage());
    }
}
