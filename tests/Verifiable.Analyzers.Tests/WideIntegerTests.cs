using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// <c>Int128</c> and <c>UInt128</c> (#194): Ints in their range, with the operators the runtimes have (checked on .NET 8 to
/// 11): wrap-around modulo 2^128, the checked operators' OverflowException, division's throws (MinValue / -1 included),
/// truncating and checked conversions to the other integers, saturating conversions from double and float, rounding to
/// double (twice for float), and decimal's range. A member the manifest does not list is refused.
/// </summary>
public class WideIntegerTests
{
    private static async Task<(List<string> Refuted, List<string> Problems)> RunAsync(string source)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync("using System;\nusing Verifiable.Contracts;\n" + source,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        var problems = diags.Where(d => d.Id is "VER101" or "VER103" or "VER105" or "VER006" or "AD0001").Select(d => d.Id + ": " + d.GetMessage()).ToList();
        return (diags.Where(d => d.Id == "VER102").Select(d => d.GetMessage()).ToList(), problems);
    }

    private static async Task<List<string>> AnalyzeAsync(string source)
    {
        var (refuted, problems) = await RunAsync(source);
        Assert.True(problems.Count == 0, string.Join("\n", problems));
        return refuted;
    }

    private static async Task AssertProvedAsync(string source)
    {
        var errors = await AnalyzeAsync(source);
        Assert.True(errors.Count == 0, string.Join("\n", errors));
    }

    private static async Task AssertRefutedAsync(string source, string? containing = null)
    {
        var errors = await AnalyzeAsync(source);
        Assert.NotEmpty(errors);
        if (containing is not null)
            Assert.Contains(errors, e => e.Contains(containing, System.StringComparison.Ordinal));
    }

    private static string Wrap(string attribute, string method) => $$"""
        [Verifiable] {{attribute}}
        public static class A
        {
            {{method}}
        }
        """;

    public static TheoryData<string> AllModes() => new("", "[CheckedArithmetic]", "[UncheckedArithmetic]");

    // ---- arithmetic ------------------------------------------------------------------------------------------

    [Theory, MemberData(nameof(AllModes))]
    public async Task BoundedArithmetic_IsExact(string mode)
    {
        await AssertProvedAsync(Wrap(mode, """
            public static Int128 Sum(long a, long b) { Spec.Ensures<Int128>(r => r == (Int128)a + b, "exact"); return (Int128)a + b; }
            public static Int128 Product(long a, long b) { Spec.Ensures<Int128>(r => r >= Int128.MinValue / 2, "fits"); return (Int128)a * b; }
            public static UInt128 Square(ulong a) { Spec.Ensures<UInt128>(r => r <= UInt128.MaxValue - 2 * (UInt128)ulong.MaxValue, "fits"); return (UInt128)a * a; }
            public static Int128 Mid(Int128 lo, Int128 hi) { Spec.Requires(lo >= 0 && lo <= hi, "range"); Spec.Ensures<Int128>(r => r >= lo && r <= hi, "inside"); return lo + (hi - lo) / 2; }
            """));
    }

    [Fact]
    public async Task DefaultArithmetic_MustNotOverflow()
    {
        await AssertRefutedAsync(Wrap("", "public static Int128 F(Int128 a) => a + 1;"), "overflow");
        await AssertRefutedAsync(Wrap("", "public static UInt128 F(UInt128 a) => a - 1;"), "overflow");
        await AssertRefutedAsync(Wrap("", "public static Int128 F(Int128 a) => -a;"), "overflow");
        await AssertRefutedAsync(Wrap("", "public static UInt128 F(UInt128 a) => -a;"), "overflow");
        await AssertRefutedAsync(Wrap("", "public static Int128 F(Int128 a) { a++; return a; }"), "overflow");
        await AssertRefutedAsync(Wrap("", "public static UInt128 F(UInt128 a) { a--; return a; }"), "overflow");
        await AssertRefutedAsync(Wrap("", "public static Int128 F(Int128 a) { a *= 2; return a; }"), "overflow");
    }

    [Fact]
    public async Task UncheckedArithmetic_WrapsModulo2To128()
    {
        await AssertProvedAsync(Wrap("[UncheckedArithmetic]", """
            public static Int128 Next(Int128 a) { Spec.Requires(a == Int128.MaxValue, "max"); Spec.Ensures<Int128>(r => r == Int128.MinValue, "wraps"); return a + 1; }
            public static UInt128 Prev(UInt128 a) { Spec.Requires(a == 0, "zero"); Spec.Ensures<UInt128>(r => r == UInt128.MaxValue, "wraps"); return a - 1; }
            public static Int128 Twice(Int128 a) { Spec.Requires(a == Int128.MaxValue, "max"); Spec.Ensures<Int128>(r => r == -2, "wraps"); return a * 2; }
            public static Int128 Negate(Int128 a) { Spec.Requires(a == Int128.MinValue, "min"); Spec.Ensures<Int128>(r => r == Int128.MinValue, "wraps"); return -a; }
            public static UInt128 NegateU(UInt128 a) { Spec.Requires(a == 1, "one"); Spec.Ensures<UInt128>(r => r == UInt128.MaxValue, "wraps"); return -a; }
            public static Int128 Inc(Int128 a) { Spec.Requires(a == Int128.MaxValue, "max"); Spec.Ensures<Int128>(r => r == Int128.MinValue, "wraps"); a++; return a; }
            public static UInt128 Dec(UInt128 a) { Spec.Requires(a == 0, "zero"); Spec.Ensures<UInt128>(r => r == UInt128.MaxValue, "wraps"); a--; return a; }
            """));
        await AssertProvedAsync(Wrap("", """
            public static Int128 Next(Int128 a) { Spec.Requires(a == Int128.MaxValue, "max"); Spec.Ensures<Int128>(r => r == Int128.MinValue, "wraps"); return unchecked(a + 1); }
            """));
    }

    [Theory, MemberData(nameof(AllModes))]
    public async Task CheckedOperators_Throw(string mode)
    {
        await AssertRefutedAsync(Wrap(mode, "public static Int128 F(Int128 a) => checked(a + 1);"), "overflow");
        await AssertRefutedAsync(Wrap(mode, "public static UInt128 F(UInt128 a) => checked(a * 3);"), "overflow");
        await AssertRefutedAsync(Wrap(mode, "public static Int128 F(Int128 a) => checked(-a);"), "overflow");
        await AssertRefutedAsync(Wrap(mode, "public static UInt128 F(UInt128 a) { checked { a++; } return a; }"), "overflow");
        await AssertProvedAsync(Wrap(mode, "public static Int128 F(Int128 a) { Spec.Requires(a < Int128.MaxValue, \"room\"); return checked(a + 1); }"));
        await AssertProvedAsync(Wrap(mode, "public static UInt128 F(UInt128 a) { Spec.Requires(a == 0, \"zero\"); return checked(-a); }"));
    }

    [Theory, MemberData(nameof(AllModes))]
    public async Task Division_ThrowsForZero_AndForMinValueByMinusOne(string mode)
    {
        await AssertRefutedAsync(Wrap(mode, "public static Int128 F(Int128 a, Int128 b) { Spec.Requires(b != 0, \"nonzero\"); return a / b; }"), "MinValue");
        await AssertRefutedAsync(Wrap(mode, "public static Int128 F(Int128 a, Int128 b) { Spec.Requires(b != 0, \"nonzero\"); return unchecked(a % b); }"), "MinValue");
        await AssertRefutedAsync(Wrap(mode, "public static UInt128 F(UInt128 a, UInt128 b) => a / b;"), "non-zero");
        await AssertProvedAsync(Wrap(mode, "public static UInt128 F(UInt128 a, UInt128 b) { Spec.Requires(b != 0, \"nonzero\"); return a % b; }"));
        await AssertProvedAsync(Wrap(mode, "public static Int128 F(Int128 a, Int128 b) { Spec.Requires(b > 0, \"positive\"); Spec.Ensures<Int128>(r => r > -b && r < b, \"bounded\"); return a % b; }"));
        await AssertProvedAsync(Wrap(mode, """
            public static Int128 Q() { Int128 a = -7; Int128 b = 2; Spec.Ensures<Int128>(r => r == -3, "truncates"); return a / b; }
            public static Int128 R() { Int128 a = -7; Int128 b = 2; Spec.Ensures<Int128>(r => r == -1, "dividend's sign"); return a % b; }
            """));
    }

    [Theory, MemberData(nameof(AllModes))]
    public async Task BitwiseAndOr_At128Bits(string mode)
    {
        await AssertProvedAsync(Wrap(mode, """
            public static Int128 Low(Int128 x) { Spec.Ensures<Int128>(r => r >= 0 && r <= 255, "a byte"); return x & 255; }
            public static Int128 Sign(Int128 x) { Spec.Requires(x == -1, "pin"); Spec.Ensures<Int128>(r => r == Int128.MinValue, "the top bit"); return x & Int128.MinValue; }
            public static UInt128 Or(UInt128 x) { Spec.Requires(x == 0, "pin"); Spec.Ensures<UInt128>(r => r == UInt128.MaxValue, "all ones"); return x | UInt128.MaxValue; }
            public static Int128 OrOne(Int128 x) { Spec.Requires(x == Int128.MinValue, "pin"); Spec.Ensures<Int128>(r => r == Int128.MinValue + 1, "low bit"); return x | 1; }
            """));
    }

    [Theory, MemberData(nameof(AllModes))]
    public async Task ComparisonAndEquality(string mode)
    {
        await AssertProvedAsync(Wrap(mode, """
            public static bool Lt(Int128 a, Int128 b) { Spec.Ensures<bool>(r => r == !(a >= b), "order"); return a < b; }
            public static bool Eq(UInt128 a, UInt128 b) { Spec.Ensures<bool>(r => r == (a == b), "equality"); return a.Equals(b); }
            public static bool Max(Int128 a) { Spec.Ensures<bool>(r => r, "MaxValue is the largest"); return a <= Int128.MaxValue && a >= Int128.MinValue; }
            public static Int128 Plus(Int128 a) { Spec.Ensures<Int128>(r => r == a, "identity"); return +a; }
            """));
    }

    // ---- conversions -----------------------------------------------------------------------------------------

    [Theory, MemberData(nameof(AllModes))]
    public async Task ExplicitNarrowing_KeepsTheLowBits(string mode)
    {
        await AssertProvedAsync(Wrap(mode, """
            public static int Low(Int128 x) { Spec.Requires(x == Int128.MaxValue - 727, "pin"); Spec.Ensures<int>(r => r == -728, "low 32 bits"); return (int)x; }
            public static long Min(Int128 x) { Spec.Requires(x == Int128.MinValue, "pin"); Spec.Ensures<long>(r => r == 0, "low 64 bits"); return (long)x; }
            public static byte B(Int128 x) { Spec.Requires(x == -300, "pin"); Spec.Ensures<byte>(r => r == 212, "low 8 bits"); return (byte)x; }
            public static UInt128 U(Int128 x) { Spec.Requires(x == -1, "pin"); Spec.Ensures<UInt128>(r => r == UInt128.MaxValue, "the same bits"); return (UInt128)x; }
            public static Int128 S(UInt128 x) { Spec.Requires(x == UInt128.MaxValue, "pin"); Spec.Ensures<Int128>(r => r == -1, "the same bits"); return (Int128)x; }
            public static UInt128 FromInt(int i) { Spec.Requires(i == -1, "pin"); Spec.Ensures<UInt128>(r => r == UInt128.MaxValue, "sign-extended"); return (UInt128)i; }
            public static Int128 Widen(long l) { Spec.Ensures<Int128>(r => r >= long.MinValue && r <= long.MaxValue, "the same value"); return l; }
            """));
    }

    [Theory, MemberData(nameof(AllModes))]
    public async Task CheckedNarrowing_Throws(string mode)
    {
        await AssertRefutedAsync(Wrap(mode, "public static long F(Int128 x) => checked((long)x);"), "range");
        await AssertRefutedAsync(Wrap(mode, "public static UInt128 F(Int128 x) => checked((UInt128)x);"), "range");
        await AssertRefutedAsync(Wrap(mode, "public static UInt128 F(int x) => checked((UInt128)x);"), "range");
        await AssertRefutedAsync(Wrap(mode, "public static char F(UInt128 x) => checked((char)x);"), "range");
        await AssertProvedAsync(Wrap(mode, "public static long F(Int128 x) { Spec.Requires(x >= 0 && x <= long.MaxValue, \"fits\"); return checked((long)x); }"));
    }

    [Theory, MemberData(nameof(AllModes))]
    public async Task FromDouble_SaturatesUnchecked_AndThrowsChecked(string mode)
    {
        await AssertProvedAsync(Wrap(mode, """
            public static Int128 Nan(double d) { Spec.Requires(double.IsNaN(d), "NaN"); Spec.Ensures<Int128>(r => r == 0, "zero"); return (Int128)d; }
            public static Int128 Inf(double d) { Spec.Requires(d == double.PositiveInfinity, "inf"); Spec.Ensures<Int128>(r => r == Int128.MaxValue, "saturates"); return (Int128)d; }
            public static Int128 NegInf(float d) { Spec.Requires(d == float.NegativeInfinity, "-inf"); Spec.Ensures<Int128>(r => r == Int128.MinValue, "saturates"); return (Int128)d; }
            public static UInt128 Neg(double d) { Spec.Requires(d == -1e30, "pin"); Spec.Ensures<UInt128>(r => r == 0, "saturates"); return (UInt128)d; }
            public static Int128 Trunc(double d) { Spec.Requires(d == -2.9, "pin"); Spec.Ensures<Int128>(r => r == -2, "toward zero"); return (Int128)d; }
            public static UInt128 NegZero(double d) { Spec.Requires(d == 0.0 && double.IsNegative(d), "-0.0"); Spec.Ensures<UInt128>(r => r == 0, "zero"); return checked((UInt128)d); }
            public static Int128 Low(double d) { Spec.Requires(d == -170141183460469231731687303715884105728.0, "-2^127"); Spec.Ensures<Int128>(r => r == Int128.MinValue, "fits"); return checked((Int128)d); }
            """));
        await AssertRefutedAsync(Wrap(mode, "public static UInt128 F(double d) { Spec.Requires(d == -0.5, \"pin\"); return checked((UInt128)d); }"), "range");
        await AssertRefutedAsync(Wrap(mode, "public static Int128 F(double d) { Spec.Requires(d == 170141183460469231731687303715884105728.0, \"2^127\"); return checked((Int128)d); }"), "range");
        await AssertRefutedAsync(Wrap(mode, "public static Int128 F(float d) { Spec.Requires(float.IsNaN(d), \"NaN\"); return checked((Int128)d); }"), "NaN");
    }

    [Theory, MemberData(nameof(AllModes))]
    public async Task ToDouble_RoundsToNearest_AndFloatRoundsTwice(string mode)
    {
        await AssertProvedAsync(Wrap(mode, """
            public static double D(Int128 x) { Spec.Requires(x == Int128.MaxValue, "pin"); Spec.Ensures<double>(r => r == 170141183460469231731687303715884105728.0, "2^127"); return (double)x; }
            public static double Small(long a) { Spec.Requires(a == -9007199254740993, "-(2^53 + 1)"); Spec.Ensures<double>(r => r == -9007199254740992.0, "the tie rounds to even"); return (double)(Int128)a; }
            public static bool Ordered(Int128 a) { Spec.Requires(a == 999, "pin"); Spec.Ensures<bool>(r => r, "exact below 2^53"); return (double)a < 1000.0; }
            public static float TwiceRounded(Int128 x)
            {
                // 2^60 + 2^36 + 1 is nearer 2^60 + 2^37 as a float, but as a double it is the tie 2^60 + 2^36, which rounds to even.
                Spec.Requires(x == 1152921573326323713, "pin");
                Spec.Ensures<float>(r => r == 1152921504606846976f, "(float)(double)x");
                return (float)x;
            }
            public static float Infinite(UInt128 x) { Spec.Requires(x == UInt128.MaxValue, "pin"); Spec.Ensures<float>(r => r == float.PositiveInfinity, "2^128 is past float.MaxValue"); return (float)x; }
            """));
        // A size in [2^88, 2^104): .NET 8 and 9 give another double than .NET 10 and 11, so no exact value is proved
        // (it is refuted, or undecided).
        var (refuted, problems) = await RunAsync(Wrap(mode, """
            public static double D(Int128 x) { Spec.Requires(x == (Int128)4294967296 * 4294967296 * 33554432 + 1, "2^89 + 1"); Spec.Ensures<double>(r => r == 618970019642690137449562112.0, "the nearest double"); return (double)x; }
            """));
        Assert.True(refuted.Any(e => e.Contains("the nearest double", System.StringComparison.Ordinal)) || problems.Any(p => p.StartsWith("VER103", System.StringComparison.Ordinal)),
            "an exact double of a value in [2^88, 2^104) was proved");
        await AssertProvedAsync(Wrap(mode, """
            public static double D(Int128 x) { Spec.Requires(x == -(Int128)4294967296 * 4294967296 * 33554432 - 1, "-2^89 - 1"); Spec.Ensures<double>(r => r < 0 && !double.IsInfinity(r), "negative and finite"); return (double)x; }
            """));
    }

    [Theory, MemberData(nameof(AllModes))]
    public async Task Decimal_Range(string mode)
    {
        await AssertRefutedAsync(Wrap(mode, "public static decimal F(Int128 x) => (decimal)x;"), "Decimal");
        await AssertRefutedAsync(Wrap(mode, "public static UInt128 F(decimal m) => (UInt128)m;"), "negative");
        await AssertProvedAsync(Wrap(mode, """
            public static decimal D(long x) { Spec.Ensures<decimal>(r => r == x, "exact"); return (decimal)(Int128)x; }
            public static Int128 T(decimal m) { Spec.Requires(m == -2.5m, "pin"); Spec.Ensures<Int128>(r => r == -2, "toward zero"); return (Int128)m; }
            public static UInt128 U(decimal m) { Spec.Requires(m == -0.9m, "pin"); Spec.Ensures<UInt128>(r => r == 0, "truncated to zero"); return (UInt128)m; }
            """));
    }

    [Theory, MemberData(nameof(AllModes))]
    public async Task NativeIntegerConversions_AtBothWidths(string mode)
    {
        await AssertProvedAsync(Wrap(mode, """
            public static Int128 Widen(nint n) { Spec.Ensures<Int128>(r => r >= long.MinValue && r <= long.MaxValue && r == n, "sign-extended"); return n; }
            public static UInt128 WidenU(nuint n) { Spec.Ensures<UInt128>(r => r <= ulong.MaxValue, "zero-extended"); return n; }
            public static nint Back(nint n) { Int128 w = n; Spec.Ensures<nint>(r => r == n, "the same value"); return checked((nint)w); }
            public static nint Fits(Int128 x) { Spec.Requires(x >= int.MinValue && x <= int.MaxValue, "fits int"); return checked((nint)x); }
            public static nuint Low(UInt128 x) { Spec.Requires(x == UInt128.MaxValue, "pin"); Spec.Ensures<nuint>(r => r == nuint.MaxValue, "all ones at either width"); return (nuint)x; }
            public static UInt128 Negative(nint n) { Spec.Requires(n == -1, "pin"); Spec.Ensures<UInt128>(r => r == UInt128.MaxValue, "sign-extended"); return unchecked((UInt128)n); }
            """));
        // Right in a 64-bit process, wrong in a 32-bit one.
        await AssertRefutedAsync(Wrap(mode, "public static nint F(Int128 x) { Spec.Requires(x >= 0 && x <= long.MaxValue, \"fits long\"); return checked((nint)x); }"), "32-bit");
        await AssertRefutedAsync(Wrap(mode, "public static long F(Int128 x) { Spec.Requires(x == (Int128)uint.MaxValue + 1, \"2^32\"); Spec.Ensures<long>(r => r == (long)x, \"kept\"); return (long)(nint)x; }"), "kept");
        await AssertRefutedAsync(Wrap(mode, "public static UInt128 F(nint n) => checked((UInt128)n);"), "range");
        await AssertRefutedAsync(Wrap(mode, "public static nuint F(UInt128 x) => checked((nuint)x);"), "range");
    }

    // ---- values in other places ---------------------------------------------------------------------------------

    [Theory, MemberData(nameof(AllModes))]
    public async Task RecordsNullablesLoopsAndArguments(string mode)
    {
        await AssertProvedAsync("public readonly record struct Money(Int128 Cents);\n" + Wrap(mode, """
            public static Money Add(Money a, long cents) { Spec.Requires(a.Cents >= 0 && a.Cents < Int128.MaxValue / 2 && cents >= 0, "small"); Spec.Ensures<Money>(r => r.Cents >= a.Cents, "grows"); return a with { Cents = a.Cents + cents }; }
            public static bool Same(Money a) { Spec.Ensures<bool>(r => r, "a record equals itself"); return a == new Money(a.Cents); }
            public static Int128 OrZero(Int128? n) { Spec.Ensures<Int128>(r => n.HasValue ? r == n.Value : r == 0, "the value or zero"); return n ?? Int128.Zero; }
            public static Int128 Twice(Int128 a) { Spec.Requires(a >= 0 && a <= long.MaxValue, "fits"); Spec.Ensures<Int128>(r => r == 2 * a, "twice"); return Plus(a, a); }
            private static Int128 Plus(Int128 a, Int128 b) { Spec.Requires(a >= 0 && a <= long.MaxValue && b >= 0 && b <= long.MaxValue, "fits"); Spec.Ensures<Int128>(r => r == a + b, "sum"); return a + b; }
            public static UInt128 Count(UInt128 n)
            {
                Spec.Requires(n <= 1000, "short");
                Spec.Ensures<UInt128>(r => r == n, "counts up to n");
                UInt128 i = 0;
                while (i < n)
                {
                    Spec.LoopInvariant(i <= n, "in range");
                    Spec.Decreases((long)(n - i), "closer to n");
                    i++;
                }
                return i;
            }
            public static Int128 Default() { Spec.Ensures<Int128>(r => r == 0, "zero"); return default; }
            """));
        await AssertRefutedAsync("public readonly record struct Money(Int128 Cents);\n" + Wrap(mode, """
            public static Money Add(Money a, long cents) { Spec.Ensures<Money>(r => r.Cents >= a.Cents, "grows"); return a with { Cents = checked(a.Cents + cents) }; }
            """));
        await AssertRefutedAsync(Wrap(mode, """
            public static Int128 OrMax(Int128? n) { Spec.Ensures<Int128>(r => r < Int128.MaxValue, "below the top"); return n ?? Int128.MaxValue; }
            """), "below the top");
    }

    // ---- what stays refused ------------------------------------------------------------------------------------

    [Theory]
    [InlineData("public static Int128 F(Int128 a) => a << 1;")]
    [InlineData("public static Int128 F(Int128 a) => a ^ 1;")]
    [InlineData("public static Int128 F(Int128 a) => ~a;")]
    [InlineData("public static Int128 F(Int128 a) => Int128.Abs(a);")]
    public async Task UnlistedMembers_AreRefused(string method)
    {
        var (_, problems) = await RunAsync(Wrap("", method));
        Assert.Contains(problems, p => p.StartsWith("VER006", System.StringComparison.Ordinal) || p.StartsWith("VER101", System.StringComparison.Ordinal));
    }

    [Fact]
    public async Task Int128_IsNoLongerAnUnmodelledType()
    {
        var (_, problems) = await RunAsync(Wrap("", "public static Int128 F(Int128 a, UInt128 b) { Spec.Requires(a < 10 && b < 10, \"small\"); return a + (Int128)b; }"));
        Assert.Empty(problems);
    }
}
