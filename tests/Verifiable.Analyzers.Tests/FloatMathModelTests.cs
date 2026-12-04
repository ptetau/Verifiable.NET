using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #199: the transcendental members of <c>Math</c>, <c>MathF</c>, <c>double</c> and <c>float</c> are fresh values
/// with only the facts every platform's C library agrees on (never computed, not even for constants); <c>CopySign</c>,
/// <c>ScaleB</c>, <c>ILogB</c>, <c>MaxNumber</c>, <c>MinNumber</c>, <c>BitIncrement</c> and <c>BitDecrement</c> are exact;
/// <c>Round(x, digits)</c> is bounded (its result changed in .NET 11).
/// </summary>
public class FloatMathModelTests
{
    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string methods) =>
        await AnalyzerTestHarness.AnalyzeAsync(
            "using System;\nusing System.Collections.Immutable;\nusing Verifiable.Contracts;\n" + $$"""
            [Verifiable]
            public static class F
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
        Assert.DoesNotContain(diags, d => d.Id is "VER101" or "VER006" or "AD0001" or "VER103");
        Assert.True(diags.Any(d => d.Id == "VER102" && d.GetMessage().Contains(message, System.StringComparison.Ordinal)),
            string.Join("\n", diags.Select(d => $"{d.Id}: {d.GetMessage()}")));
    }

    private static async Task AssertRefusedAsync(string methods, params string[] ids)
    {
        var diags = await AnalyzeAsync(methods);
        Assert.True(diags.Any(d => ids.Contains(d.Id)), string.Join("\n", diags.Select(d => $"{d.Id}: {d.GetMessage()}")));
    }

    [Fact]
    public async Task Exp_IsNotNegative_FiniteUpTo709_AndOneAtZero()
    {
        await AssertProvedAsync("""
            public static double Sigmoid(double x)
            {
                Spec.Requires(!double.IsNaN(x), "a number");
                Spec.Ensures<double>(r => r >= 0.0 && r <= 1.0, "a probability");
                return 1.0 / (1.0 + Math.Exp(-x));
            }
            public static double Growth(double x)
            {
                Spec.Requires(x >= 1.0 && x <= 700.0, "bounded");
                Spec.Ensures<double>(r => r >= 1.0 && !double.IsInfinity(r), "at least 1 and finite");
                return Math.Exp(x);
            }
            public static double AtZero()
            {
                Spec.Ensures<double>(r => r == 1.0, "e^0");
                return Math.Exp(0.0);
            }
            public static float Single(float x)
            {
                Spec.Requires(x <= 88f, "small");
                Spec.Ensures<float>(r => !float.IsInfinity(r), "finite");
                return MathF.Exp(x);
            }
            """);
        // Exp underflows to +0, so it is not always positive.
        await AssertRefutedAsync("""
            public static double Positive(double x)
            {
                Spec.Requires(!double.IsNaN(x), "a number");
                Spec.Ensures<double>(r => r > 0.0, "positive");
                return Math.Exp(x);
            }
            """, "positive");
    }

    [Fact]
    public async Task Constants_AreNotFolded()
    {
        // The platform's exp is not correctly rounded everywhere, so no call is computed, not even Exp(1).
        await AssertRefutedAsync("""
            public static double E()
            {
                Spec.Ensures<double>(r => r == Math.E, "e");
                return Math.Exp(1.0);
            }
            """, "e");
        await AssertRefutedAsync("""
            public static double Kilo()
            {
                Spec.Ensures<double>(r => r == 1024.0, "2^10");
                return Math.Pow(2.0, 10.0);
            }
            """, "2^10");
        // Two calls with the same argument are not known to agree (the JIT may fold one of them).
        await AssertRefutedAsync("""
            public static bool Twice(double x)
            {
                Spec.Requires(x == 0.5, "fixed");
                Spec.Ensures<bool>(r => r, "same");
                return Math.Sin(x) == Math.Sin(x);
            }
            """, "same");
    }

    [Fact]
    public async Task Trigonometry_StaysInRange()
    {
        await AssertProvedAsync("""
            public static double Wave(double x)
            {
                Spec.Requires(!double.IsInfinity(x) && !double.IsNaN(x), "finite");
                Spec.Ensures<double>(r => r >= -2.0 && r <= 2.0, "bounded");
                return Math.Sin(x) + Math.Cos(x);
            }
            public static double Angle(double y, double x)
            {
                Spec.Requires(!double.IsNaN(x) && !double.IsNaN(y), "numbers");
                Spec.Ensures<double>(r => r >= -3.1416 && r <= 3.1416, "an angle");
                return Math.Atan2(y, x);
            }
            public static double Up(double y, double x)
            {
                Spec.Requires(y >= 0.0 && !double.IsNegative(y) && !double.IsNaN(x), "upper half (not -0, whose angle may be -pi)");
                Spec.Ensures<double>(r => r >= 0.0, "not negative");
                return Math.Atan2(y, x);
            }
            public static float Tilt(float x)
            {
                Spec.Requires(x >= -1f && x <= 1f, "in the domain");
                Spec.Ensures<float>(r => r >= 0f && r <= 3.1416f, "an angle");
                return MathF.Acos(x);
            }
            """);
        // Math.PI is below pi and Atan2(0, -1) rounds to it, but another platform may be a unit above.
        await AssertRefutedAsync("""
            public static double Angle(double y, double x)
            {
                Spec.Requires(!double.IsNaN(x) && !double.IsNaN(y), "numbers");
                Spec.Ensures<double>(r => r <= Math.PI, "at most pi");
                return Math.Atan2(y, x);
            }
            """, "at most pi");
        await AssertRefutedAsync("""
            public static double Huge(double x)
            {
                Spec.Ensures<double>(r => r >= -1.0 && r <= 1.0, "bounded");
                return Math.Sin(x);
            }
            """, "bounded");
    }

    [Fact]
    public async Task LogAndPow_SpecialValues()
    {
        await AssertProvedAsync("""
            public static double Negative(double x)
            {
                Spec.Requires(x < 0.0, "negative");
                Spec.Ensures<double>(r => double.IsNaN(r), "no log");
                return Math.Log(x) + Math.Log2(x) * Math.Log10(x);
            }
            public static double One()
            {
                Spec.Ensures<double>(r => r == 0.0, "log 1");
                return Math.Log(1.0);
            }
            public static double Square(double x, double y)
            {
                Spec.Requires(x > 0.0 && !double.IsNaN(y), "a positive base");
                Spec.Ensures<double>(r => r >= 0.0, "not negative");
                return Math.Pow(x, y);
            }
            public static double Zero(double x)
            {
                Spec.Ensures<double>(r => r == 1.0, "x^0");
                return Math.Pow(x, 0.0);
            }
            public static double Root(double x)
            {
                Spec.Requires(x < 0.0 && !double.IsInfinity(x), "negative");
                Spec.Ensures<double>(r => double.IsNaN(r), "no real root");
                return Math.Pow(x, 0.5);
            }
            """);
        await AssertRefutedAsync("""
            public static double Ln(double x)
            {
                Spec.Requires(x > 1.0, "above 1");
                Spec.Ensures<double>(r => r > 0.0, "positive");
                return Math.Log(x);
            }
            """, "positive");
    }

    [Fact]
    public async Task ExactMembers_AreExact()
    {
        await AssertProvedAsync("""
            public static double Sign()
            {
                Spec.Ensures<double>(r => r == -3.0, "copied");
                return Math.CopySign(3.0, -0.0);
            }
            public static double Scale(double x)
            {
                Spec.Requires(x >= 1.0 && x <= 4.0, "small");
                Spec.Ensures<double>(r => r == x * 8.0, "times 8");
                return Math.ScaleB(x, 3);
            }
            public static double Overflow()
            {
                Spec.Ensures<double>(r => double.IsPositiveInfinity(r), "overflows");
                return Math.ScaleB(1.0, 1024);
            }
            public static double Subnormal()
            {
                Spec.Ensures<double>(r => r == 2 * double.Epsilon, "rounds once, ties to even");
                return Math.ScaleB(1.5, -1074);
            }
            public static int Exponent(double x)
            {
                Spec.Requires(x >= 1.0 && x < 2.0, "in [1, 2)");
                Spec.Ensures<int>(r => r == 0, "exponent 0");
                return Math.ILogB(x);
            }
            public static int Tiny()
            {
                Spec.Ensures<int>(r => r == -1074, "the least subnormal");
                return Math.ILogB(double.Epsilon);
            }
            public static int OfZero()
            {
                Spec.Ensures<int>(r => r == int.MinValue, "zero");
                return Math.ILogB(0.0);
            }
            public static double Next()
            {
                Spec.Ensures<double>(r => r == 1.0000000000000002, "next");
                return Math.BitIncrement(1.0);
            }
            public static double Above(double x)
            {
                Spec.Requires(!double.IsNaN(x) && !double.IsPositiveInfinity(x), "not NaN or +Infinity");
                Spec.Ensures<double>(r => r > x, "above");
                return Math.BitIncrement(x);
            }
            public static float Below(float x)
            {
                Spec.Requires(!float.IsNaN(x) && !float.IsNegativeInfinity(x), "not NaN or -Infinity");
                Spec.Ensures<float>(r => r < x, "below");
                return MathF.BitDecrement(x);
            }
            public static double Larger(double x)
            {
                Spec.Ensures<double>(r => double.IsNaN(x) ? r == 1.0 : r == Math.Max(x, 1.0), "NaN loses");
                return double.MaxNumber(x, 1.0);
            }
            public static double PositiveZero()
            {
                Spec.Ensures<double>(r => r == 0.0 && !double.IsNegative(r), "+0 above -0");
                return double.MaxNumber(-0.0, 0.0);
            }
            """);
        // The sign of a NaN is not modelled: CopySign by a NaN may give either sign.
        await AssertRefutedAsync("""
            public static double ByNaN(double y)
            {
                Spec.Requires(double.IsNaN(y), "NaN");
                Spec.Ensures<double>(r => r == 1.0, "positive");
                return Math.CopySign(1.0, y);
            }
            """, "positive");
    }

    [Fact]
    public async Task RoundWithDigits_IsBounded()
    {
        await AssertProvedAsync("""
            public static double Cents(double x)
            {
                Spec.Requires(x >= -1000000.0 && x <= 1000000.0, "an amount");
                Spec.Ensures<double>(r => r - x <= 0.0051 && x - r <= 0.0051, "to the cent");
                return Math.Round(x, 2);
            }
            public static double Whole(double x)
            {
                Spec.Ensures<double>(r => r == Math.Round(x) || double.IsNaN(x), "0 digits");
                return Math.Round(x, 0, MidpointRounding.ToEven);
            }
            public static float Down(float x)
            {
                Spec.Requires(x > 0f, "positive");
                Spec.Ensures<float>(r => r >= 0f, "not negative");
                return MathF.Round(x, 3, MidpointRounding.ToZero);
            }
            """);
        // .NET 8 to 10 give 18.826, .NET 11 gives 18.82601: neither is proved.
        await AssertRefutedAsync("""
            public static double Up()
            {
                Spec.Ensures<double>(r => r == 18.826, "unchanged");
                return Math.Round(18.826, 5, MidpointRounding.ToPositiveInfinity);
            }
            """, "unchanged");
        await AssertRefusedAsync("""
            public static double Many(double x) { Spec.Ensures<double>(r => true, "returns"); return Math.Round(x, 16); }
            """, "VER006", "VER101");
        await AssertRefusedAsync("""
            public static double Some(double x, int d) { Spec.Requires(d >= 0 && d <= 3, "few"); Spec.Ensures<double>(r => true, "returns"); return Math.Round(x, d); }
            """, "VER006", "VER101");
        await AssertRefusedAsync("""
            public static float Seven(float x) { Spec.Ensures<float>(r => true, "returns"); return MathF.Round(x, 7); }
            """, "VER006", "VER101");
    }

    [Fact]
    public async Task InsideQuantifiers_Refused()
    {
        await AssertRefusedAsync("""
            public static bool All(ImmutableArray<double> xs)
            {
                Spec.Requires(!xs.IsDefault, "set");
                Spec.Ensures<bool>(r => Spec.ForAll(0, xs.Length, k => Math.Exp(xs[k]) >= 0.0 || double.IsNaN(xs[k])), "positive");
                return true;
            }
            """, "VER101");
    }
}
