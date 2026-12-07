using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #194: <c>nint</c> and <c>nuint</c> are 32 bits in a 32-bit process and 64 bits in a 64-bit one. An AnyCPU
/// assembly runs in both, so a proof must hold at both widths: what is right on 64-bit but overflows, wraps or throws on
/// 32-bit is refuted, and the message names the width. An assembly built for one platform (x64, x86, ...) only loads in
/// that kind of process, so only that width is checked.
/// </summary>
public class NativeIntegerTests
{
    private static async Task<List<string>> AnalyzeAsync(string source, Platform platform = Platform.AnyCpu)
    {
        var diags = await AnalyzerTestHarness.AnalyzeOnPlatformAsync(
            "using System;\nusing Verifiable.Contracts;\n" + source, platform, null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        var problems = diags.Where(d => d.Id is "VER101" or "VER103" or "VER105" or "VER006" or "AD0001" || d.Severity == DiagnosticSeverity.Error && d.Id != "VER102")
            .Select(d => d.Id + ": " + d.GetMessage()).ToList();
        Assert.True(problems.Count == 0, string.Join("\n", problems));
        return diags.Where(d => d.Id == "VER102").Select(d => d.GetMessage()).ToList();
    }

    private static async Task AssertProvedAsync(string source, Platform platform = Platform.AnyCpu) =>
        Assert.Empty(await AnalyzeAsync(source, platform));

    private static async Task AssertRefutedAsync(string source, string? containing = null, Platform platform = Platform.AnyCpu)
    {
        var errors = await AnalyzeAsync(source, platform);
        Assert.NotEmpty(errors);
        if (containing is not null)
            Assert.True(errors.Any(e => e.Contains(containing, System.StringComparison.Ordinal)), string.Join("\n----\n", errors));
    }

    private static string Wrap(string methods, string attribute = "") => $$"""
        [Verifiable] {{attribute}}
        public static class A
        {
            {{methods}}
        }
        """;

    public static TheoryData<string> AllModes() => new(["", "[CheckedArithmetic]", "[UncheckedArithmetic]"]);

    // ---- arithmetic ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task CheckedNegationOfNint_WrapsAfterTheRefutedOverflow_LikeSubtraction()
    {
        // #274: under [CheckedArithmetic] the result wraps even once its Overflow obligation is refuted; -x did not on nint.
        var errors = await AnalyzeAsync("""
            [Verifiable, CheckedArithmetic]
            public static class V
            {
                public static nint NegN(nint x)
                {
                    Spec.Requires(x == unchecked((nint)long.MinValue), "min");
                    Spec.Ensures<nint>(r => (long)r == long.MinValue, "pinned result");
                    return -x;
                }
            }
            """, Platform.X64);
        Assert.Contains(errors, e => e.Contains("Negat", System.StringComparison.OrdinalIgnoreCase) || e.Contains("overflow", System.StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(errors, e => e.Contains("pinned result", System.StringComparison.Ordinal));
    }

    [Theory, MemberData(nameof(AllModes))]
    public async Task ArithmeticThatFitsBothWidths_IsProved(string mode)
    {
        await AssertProvedAsync(Wrap("""
            public static nint Add(nint a, nint b)
            {
                Spec.Requires(a >= -1000 && a <= 1000 && b >= -1000 && b <= 1000, "small");
                Spec.Ensures<nint>(r => r == a + b && r >= -2000 && r <= 2000, "the sum");
                return a + b;
            }
            public static nuint Mul(nuint a)
            {
                Spec.Requires(a <= 60000, "small");
                Spec.Ensures<nuint>(r => r <= 3600000000, "fits 32 bits");
                return a * a;
            }
            public static nint Inc(nint a)
            {
                Spec.Requires(a >= 0 && a < 100, "small");
                Spec.Ensures<nint>(r => r == a + 2, "two more");
                a++;
                a += 1;
                return a;
            }
            public static nint Div(nint a, nint b)
            {
                Spec.Requires(b > 0, "a positive divisor");
                Spec.Ensures<nint>(r => r == a / b, "the quotient");
                return a / b;
            }
            """, mode));
    }

    [Fact]
    public async Task AdditionThatOverflowsOnlyOn32Bit_IsRefutedAndTheWidthIsNamed()
    {
        const string program = """
            public static nint Next(nint a)
            {
                Spec.Requires(a >= 0 && a <= int.MaxValue, "an int");
                return a + 1;
            }
            """;
        await AssertRefutedAsync(Wrap(program), "in a 32-bit process");
        await AssertProvedAsync(Wrap(program), Platform.X64);
        await AssertProvedAsync(Wrap(program), Platform.Arm64);
        await AssertRefutedAsync(Wrap(program), "overflow", Platform.X86);
    }

    [Fact]
    public async Task UncheckedWrap_IsTheWrapOfTheProcessWidth()
    {
        const string program = """
            public static nint Next(nint a)
            {
                Spec.Requires(a == int.MaxValue, "pinned");
                Spec.Ensures<nint>(r => r > 0, "positive");
                return unchecked(a + 1);
            }
            """;
        await AssertRefutedAsync(Wrap(program), "positive");
        await AssertProvedAsync(Wrap(program), Platform.X64);
        await AssertProvedAsync(Wrap("""
            public static nint Next(nint a)
            {
                Spec.Requires(a == int.MaxValue, "pinned");
                Spec.Ensures<nint>(r => r == int.MinValue, "wraps");
                return unchecked(a + 1);
            }
            """), Platform.X86);
        await AssertProvedAsync(Wrap("""
            public static nuint Prev(nuint a)
            {
                Spec.Requires(a == 0, "pinned");
                Spec.Ensures<nuint>(r => r == nuint.MaxValue && r >= uint.MaxValue, "wraps to the top");
                return a - 1;
            }
            """, "[UncheckedArithmetic]"));
    }

    [Fact]
    public async Task MinValueDividedByMinusOne_Throws()
    {
        await AssertRefutedAsync(Wrap("""
            public static nint Div(nint a, nint b)
            {
                Spec.Requires(b != 0, "a divisor");
                return a / b;
            }
            """, "[UncheckedArithmetic]"), "MinValue / -1");
        await AssertProvedAsync(Wrap("""
            public static nint Rem(nint a, nint b)
            {
                Spec.Requires(b > 0, "a positive divisor");
                Spec.Ensures<nint>(r => r < b, "a remainder");
                return a % b;
            }
            """));
    }

    [Fact]
    public async Task NegationOfMinValue_Overflows()
    {
        await AssertRefutedAsync(Wrap("public static nint Neg(nint a) => -a;"), "overflow");
        await AssertProvedAsync(Wrap("""
            public static nint Neg(nint a)
            {
                Spec.Requires(a > int.MinValue, "not the 32-bit minimum");
                Spec.Ensures<nint>(r => r + a == 0, "the negation");
                return -a;
            }
            """));
        await AssertRefutedAsync(Wrap("""
            public static nint Neg(nint a)
            {
                Spec.Requires(a > long.MinValue, "not the 64-bit minimum");
                return -a;
            }
            """), "in a 32-bit process");
    }

    // ---- MaxValue, MinValue and Size ------------------------------------------------------------------------------

    [Fact]
    public async Task MaxValue_IsTheProcesss()
    {
        await AssertProvedAsync(Wrap("""
            public static nint Max() { Spec.Ensures<nint>(r => r >= int.MaxValue && r <= long.MaxValue, "32 or 64 bits"); return nint.MaxValue; }
            public static nint Min() { Spec.Ensures<nint>(r => r <= int.MinValue, "at most the 32-bit minimum"); return nint.MinValue; }
            public static nuint UMax() { Spec.Ensures<nuint>(r => r >= uint.MaxValue, "at least 32 bits"); return nuint.MaxValue; }
            public static int Size() { Spec.Ensures<int>(r => r == 4 || r == 8, "4 or 8 bytes"); return nint.Size; }
            public static bool Consistent() { Spec.Ensures<bool>(r => r, "the size is the width"); return (nint.Size == 8) == (nint.MaxValue == long.MaxValue); }
            """));
        await AssertRefutedAsync(Wrap("""
            public static nint Max() { Spec.Ensures<nint>(r => r == long.MaxValue, "64 bits"); return nint.MaxValue; }
            """), "64 bits");
        await AssertRefutedAsync(Wrap("""
            public static nint Max() { Spec.Ensures<nint>(r => r == int.MaxValue, "32 bits"); return nint.MaxValue; }
            """), "32 bits");
        await AssertProvedAsync(Wrap("""
            public static nint Max() { Spec.Ensures<nint>(r => r == long.MaxValue, "64 bits"); return nint.MaxValue; }
            public static int Size() { Spec.Ensures<int>(r => r == 8, "8 bytes"); return nint.Size; }
            """), Platform.X64);
        await AssertProvedAsync(Wrap("""
            public static nint Max() { Spec.Ensures<nint>(r => r == int.MaxValue, "32 bits"); return nint.MaxValue; }
            public static nuint UMax() { Spec.Ensures<nuint>(r => r == uint.MaxValue, "32 bits"); return nuint.MaxValue; }
            """), Platform.X86);
    }

    [Fact]
    public async Task AParameter_IsInTheRangeOfTheProcessWidth()
    {
        await AssertProvedAsync(Wrap("""
            public static long Widen(nint a) { Spec.Ensures<long>(r => r >= nint.MinValue && r <= nint.MaxValue, "a nint"); return a; }
            public static ulong WidenU(nuint a) { Spec.Ensures<ulong>(r => r <= nuint.MaxValue, "a nuint"); return a; }
            """));
        await AssertRefutedAsync(Wrap("""
            public static long Widen(nint a) { Spec.Ensures<long>(r => r >= int.MinValue && r <= int.MaxValue, "an int"); return a; }
            """), "an int");
        await AssertProvedAsync(Wrap("""
            public static long Widen(nint a) { Spec.Ensures<long>(r => r >= int.MinValue && r <= int.MaxValue, "an int"); return a; }
            """), Platform.X86);
    }

    // ---- conversions --------------------------------------------------------------------------------------------

    [Theory, MemberData(nameof(AllModes))]
    public async Task Conversions_AreThoseOfTheProcessWidth(string mode)
    {
        await AssertProvedAsync(Wrap("""
            public static nint FromInt(int a) { Spec.Ensures<nint>(r => r == a, "sign extension"); return a; }
            public static long ToLong(nint a) { Spec.Ensures<long>(r => r == a, "exact"); return a; }
            public static int ToIntChecked(nint a) { Spec.Requires(a >= -5 && a <= 5, "small"); Spec.Ensures<int>(r => r == a, "exact"); return checked((int)a); }
            public static int ToIntUnchecked(nint a) { Spec.Requires(a == -1, "pinned"); Spec.Ensures<int>(r => r == -1, "the low bits"); return unchecked((int)a); }
            public static ulong ToULong(nint a) { Spec.Requires(a == -1, "pinned"); Spec.Ensures<ulong>(r => r == ulong.MaxValue, "sign extended"); return unchecked((ulong)a); }
            public static nuint ToNuint(nint a) { Spec.Requires(a == -1, "pinned"); Spec.Ensures<nuint>(r => r == nuint.MaxValue, "all ones"); return unchecked((nuint)a); }
            public static nint FromLongInRange(long a) { Spec.Requires(a >= int.MinValue && a <= int.MaxValue, "an int"); Spec.Ensures<nint>(r => r == a, "exact"); return checked((nint)a); }
            public static double ToDouble(nint a) { Spec.Requires(a == 3, "pinned"); Spec.Ensures<double>(r => r == 3.0, "exact"); return a; }
            public static decimal ToDecimal(nint a) { Spec.Ensures<decimal>(r => r == a, "exact"); return a; }
            """, mode));
    }

    [Fact]
    public async Task ANarrowingThatOnlyA32BitProcessDoes_IsRefuted()
    {
        const string truncation = """
            public static nint FromLong(long a)
            {
                Spec.Requires(a == 3000000000L, "pinned");
                Spec.Ensures<nint>(r => r == 3000000000L, "kept");
                return unchecked((nint)a);
            }
            """;
        await AssertRefutedAsync(Wrap(truncation), "kept");
        await AssertProvedAsync(Wrap(truncation), Platform.X64);

        const string check = """
            public static nint FromLong(long a)
            {
                Spec.Requires(a >= 0, "non-negative");
                return checked((nint)a);
            }
            """;
        await AssertRefutedAsync(Wrap(check), "in a 32-bit process");
        await AssertRefutedAsync(Wrap(check), "Checked cast", Platform.X86);

        const string fromUint = """
            public static nint FromUInt(uint a)
            {
                Spec.Ensures<nint>(r => r >= 0, "non-negative");
                return unchecked((nint)a);
            }
            """;
        await AssertRefutedAsync(Wrap(fromUint), "non-negative");
        await AssertProvedAsync(Wrap(fromUint), Platform.X64);
    }

    [Fact]
    public async Task DecimalToNint_ThrowsOutsideLongAndWrapsOn32Bit()
    {
        const string program = """
            public static nint F(decimal d)
            {
                Spec.Requires(d == 3000000000.5m, "pinned");
                Spec.Ensures<nint>(r => r == 3000000000L, "truncated");
                return (nint)d;
            }
            """;
        await AssertProvedAsync(Wrap(program), Platform.X64);
        await AssertRefutedAsync(Wrap(program), "truncated");
        await AssertProvedAsync(Wrap("""
            public static nint F(decimal d)
            {
                Spec.Requires(d == 3000000000m, "pinned");
                Spec.Ensures<nint>(r => r == -1294967296, "the low 32 bits");
                return (nint)d;
            }
            public static nuint G(decimal d)
            {
                Spec.Requires(d == 4294967297m, "pinned");
                Spec.Ensures<nuint>(r => r == 1, "the low 32 bits");
                return (nuint)d;
            }
            """), Platform.X86);
        await AssertRefutedAsync(Wrap("public static nint F(decimal d) { Spec.Requires(d == 3000000000m, \"pinned\"); return checked((nint)d); }"), "in a 32-bit process");
        await AssertRefutedAsync(Wrap("public static nint F(decimal d) { Spec.Requires(d == 1e19m, \"pinned\"); return (nint)d; }"), "Int64");
    }

    [Fact]
    public async Task ACompoundAssignmentWithALongOperand_IsRefused()
    {
        var diags = await AnalyzerTestHarness.AnalyzeOnPlatformAsync(
            "using System;\nusing Verifiable.Contracts;\n" + Wrap("public static nint F(nint a, long b) { Spec.Requires(a == 0 && b == 0, \"zero\"); a += (nint)0; checked { a += b; } return a; }"),
            Platform.AnyCpu, null, new VerifiableSmtAnalyzer());
        Assert.Contains(diags, d => d.Id == "VER101" && d.GetMessage().Contains("compound assignment", System.StringComparison.Ordinal));
    }

    // ---- bits ---------------------------------------------------------------------------------------------------

    [Theory, MemberData(nameof(AllModes))]
    public async Task ShiftCount_IsMaskedByTheProcessWidth(string mode)
    {
        const string program = """
            public static nint Shl(nint x)
            {
                Spec.Requires(x == 1, "pinned");
                Spec.Ensures<nint>(r => r == ((nint)1 << 8) || r == (nint)1099511627776L, "2^40 or, masked to 8, 2^8");
                return x << 40;
            }
            """;
        await AssertProvedAsync(Wrap(program, mode));
        await AssertRefutedAsync(Wrap("""
            public static nint Shl(nint x)
            {
                Spec.Requires(x == 1, "pinned");
                Spec.Ensures<nint>(r => r > 65536, "large");
                return x << 40;
            }
            """, mode), "large");
        await AssertProvedAsync(Wrap("""
            public static nint Shl(nint x, int n)
            {
                Spec.Requires(x == 1 && n == 40, "pinned");
                Spec.Ensures<nint>(r => r == 1099511627776L, "2^40");
                return x << n;
            }
            public static nint Not(nint x) { Spec.Ensures<nint>(r => r == -1 - x, "complement"); return ~x; }
            public static nuint NotU(nuint x) { Spec.Ensures<nuint>(r => r == nuint.MaxValue - x, "complement"); return ~x; }
            public static nint And(nint x) { Spec.Ensures<nint>(r => r >= 0 && r <= 255, "a byte"); return x & 0xFF; }
            """, mode), Platform.X64);
    }

    // ---- Math ---------------------------------------------------------------------------------------------------

    [Theory, MemberData(nameof(AllModes))]
    public async Task MathMembers_AreModelled(string mode)
    {
        await AssertProvedAsync(Wrap("""
            public static nint Abs(nint a) { Spec.Requires(a > int.MinValue, "not the 32-bit minimum"); Spec.Ensures<nint>(r => r >= 0, "non-negative"); return Math.Abs(a); }
            public static nint Max(nint a, nint b) { Spec.Ensures<nint>(r => r >= a && r >= b && (r == a || r == b), "the larger"); return Math.Max(a, b); }
            public static nuint MinU(nuint a, nuint b) { Spec.Ensures<nuint>(r => r <= a && r <= b, "the smaller"); return Math.Min(a, b); }
            public static nint Clamp(nint a) { Spec.Ensures<nint>(r => r >= -3 && r <= 3, "clamped"); return Math.Clamp(a, -3, 3); }
            public static nuint ClampU(nuint a) { Spec.Ensures<nuint>(r => r >= 1 && r <= 3, "clamped"); return Math.Clamp(a, 1, 3); }
            public static int Sign(nint a) { Spec.Ensures<int>(r => r == (a > 0 ? 1 : a < 0 ? -1 : 0), "the sign"); return Math.Sign(a); }
            """, mode));
    }

    [Fact]
    public async Task MathAbsOfMinValue_AndClampWithMinAboveMax_Throw()
    {
        await AssertRefutedAsync(Wrap("public static nint Abs(nint a) => Math.Abs(a);"), "Math.Abs(MinValue)");
        await AssertRefutedAsync(Wrap("""
            public static nint Abs(nint a) { Spec.Requires(a > long.MinValue, "not the 64-bit minimum"); return Math.Abs(a); }
            """), "in a 32-bit process");
        await AssertProvedAsync(Wrap("""
            public static nint Abs(nint a) { Spec.Requires(a > long.MinValue, "not the 64-bit minimum"); return Math.Abs(a); }
            """), Platform.X64);
        await AssertRefutedAsync(Wrap("public static nint Clamp(nint a, nint lo, nint hi) => Math.Clamp(a, lo, hi);"), "min <= max");
        await AssertRefutedAsync(Wrap("public static nuint Clamp(nuint a, nuint lo, nuint hi) => Math.Clamp(a, lo, hi);"), "min <= max");
    }

    // ---- what stays refused ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData("public static string F(nint a) => a.ToString();")]
    [InlineData("public static nint F(string s) => nint.Parse(s);")]
    [InlineData("public static nint F() => IntPtr.Zero;")]
    [InlineData("public static nint F(int a) => new IntPtr(a);")]
    [InlineData("public static nint F(nint a) => IntPtr.Add(a, 1);")]
    [InlineData("public static nint F(long a) => nint.CreateChecked(a);")]
    [InlineData("public static nint F(nint a) => nint.Abs(a);")]
    public async Task FrameworkMembersWithoutAModel_AreRefused(string method)
    {
        var diags = await AnalyzerTestHarness.AnalyzeOnPlatformAsync(
            "using System;\nusing Verifiable.Contracts;\n" + Wrap(method), Platform.AnyCpu, null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error && d.Id is "VER006" or "VER101");
    }
}
