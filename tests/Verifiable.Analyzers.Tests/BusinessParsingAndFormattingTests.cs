using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

public class BusinessParsingAndFormattingTests
{
    private static string Wrap(string body) => $$"""
        using System;
        using System.Globalization;
        using Verifiable.Contracts;

        namespace Sample;

        [Verifiable]
        public static class BusinessOps
        {
        {{body}}
        }
        """;

    [Fact]
    public async Task ConstantParsing_Decimal_Calendar_TimeSpan_Guid_ProvesExactValuesAndFailureDefaults()
    {
        var source = Wrap("""
                public static bool DecimalConstantParse()
                {
                    Spec.Ensures<bool>(r => r);
                    var ok = decimal.TryParse("123.45", NumberStyles.Number, CultureInfo.InvariantCulture, out var d);
                    var bad = decimal.TryParse("not-a-decimal", NumberStyles.Number, CultureInfo.InvariantCulture, out var fallback);
                    var empty = decimal.TryParse("", CultureInfo.InvariantCulture, out var emptyVal);
                    return ok && d == 123.45m && !bad && fallback == 0m && !empty && emptyVal == 0m;
                }

                public static bool CalendarConstantParse()
                {
                    Spec.Ensures<bool>(r => r);
                    var dOk = DateOnly.TryParseExact("2024-02-29", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d);
                    var dBad = DateOnly.TryParse("", CultureInfo.InvariantCulture, out var dDef);
                    var tOk = TimeOnly.TryParseExact("09:05:03", "HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t);
                    var dtOk = DateTime.TryParseExact("2024-01-05T09:05:03", "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt);
                    var dtoOk = DateTimeOffset.TryParseExact("2024-01-05T09:05:03.0000000Z", "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto);
                    var tsOk = TimeSpan.TryParseExact("1.02:03:04", "c", CultureInfo.InvariantCulture, out var ts);
                    return dOk && d == new DateOnly(2024, 2, 29)
                        && !dBad && dDef == default(DateOnly)
                        && tOk && t == new TimeOnly(9, 5, 3)
                        && dtOk && dt == new DateTime(2024, 1, 5, 9, 5, 3)
                        && dtoOk && dto.Offset == TimeSpan.Zero
                        && tsOk && ts == new TimeSpan(1, 2, 3, 4);
                }

                public static bool GuidConstantParseAndOrdering()
                {
                    Spec.Ensures<bool>(r => r);
                    var ok1 = Guid.TryParseExact("00000000-0000-0000-0000-000000000001", "D", out var g1);
                    var ok2 = Guid.TryParse("00000000-0000-0000-0000-000000000002", out var g2);
                    var bad = Guid.TryParse("invalid-guid", out var gBad);
                    return ok1 && ok2 && g1 < g2 && !bad && gBad == Guid.Empty;
                }
            """);

        await CheckClean(source);
    }

    [Fact]
    public async Task SymbolicParsing_FailureSetsDefault_NullOrEmptyRejected()
    {
        var source = Wrap("""
                public static bool DecimalFailureDefaultsToZero(string? s)
                {
                    Spec.Ensures<bool>(r => r);
                    if (!decimal.TryParse(s, CultureInfo.InvariantCulture, out var v))
                    {
                        return v == 0m;
                    }

                    return s != null && s.Length > 0;
                }

                public static bool DateOnlyFailureDefaults(string? s)
                {
                    Spec.Ensures<bool>(r => r);
                    if (!DateOnly.TryParse(s, CultureInfo.InvariantCulture, out var v))
                    {
                        return v == default(DateOnly);
                    }

                    return s != null && s.Length > 0;
                }

                public static bool TimeOnlyFailureDefaults(string? s)
                {
                    Spec.Ensures<bool>(r => r);
                    if (!TimeOnly.TryParse(s, CultureInfo.InvariantCulture, out var v))
                    {
                        return v == default(TimeOnly);
                    }

                    return s != null && s.Length > 0;
                }

                public static bool TimeSpanFailureDefaults(string? s)
                {
                    Spec.Ensures<bool>(r => r);
                    if (!TimeSpan.TryParse(s, CultureInfo.InvariantCulture, out var v))
                    {
                        return v == TimeSpan.Zero;
                    }

                    return s != null && s.Length > 0;
                }

                public static bool GuidFailureDefaults(string? s)
                {
                    Spec.Ensures<bool>(r => r);
                    if (!Guid.TryParse(s, out var v))
                    {
                        return v == Guid.Empty;
                    }

                    return s != null && s.Length > 0;
                }

                public static bool NullInputsAlwaysFail()
                {
                    Spec.Ensures<bool>(r => r);
                    string? n = null;
                    return !decimal.TryParse(n, CultureInfo.InvariantCulture, out _)
                        && !DateOnly.TryParse(n, CultureInfo.InvariantCulture, out _)
                        && !TimeOnly.TryParse(n, CultureInfo.InvariantCulture, out _)
                        && !DateTime.TryParseExact(n, "s", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                        && !DateTimeOffset.TryParseExact(n, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                        && !TimeSpan.TryParse(n, CultureInfo.InvariantCulture, out _)
                        && !Guid.TryParse(n, out _);
                }
            """);

        await CheckClean(source);
    }

    [Fact]
    public async Task DateTimeTryParse_AmbientClockDependent_IsRejectedWithVer006()
    {
        var source = Wrap("""
                public static bool ParseTimeOnlyString(string s)
                {
                    return DateTime.TryParse(s, CultureInfo.InvariantCulture, out _);
                }
            """);

        await CheckExpecting(source, "VER006");
    }

    [Fact]
    public async Task Formatting_BoolAndIntegers_IncludingNegativeMinValueAndNativeInts_ProvesExactStrings()
    {
        var source = Wrap("""
                public static bool BoolFormatting(bool flag)
                {
                    Spec.Ensures<bool>(r => r);
                    return true.ToString(CultureInfo.InvariantCulture) == "True"
                        && false.ToString() == "False"
                        && flag.ToString(CultureInfo.InvariantCulture) == (flag ? "True" : "False");
                }

                public static bool SignedAndUnsignedIntFormatting()
                {
                    Spec.Ensures<bool>(r => r);
                    int neg = -42;
                    int minVal = int.MinValue;
                    uint u = 99u;
                    nint nNeg = -9;
                    nuint nu = 17;
                    return neg.ToString(CultureInfo.InvariantCulture) == "-42"
                        && minVal.ToString(CultureInfo.InvariantCulture) == "-2147483648"
                        && u.ToString(CultureInfo.InvariantCulture) == "99"
                        && nNeg.ToString(CultureInfo.InvariantCulture) == "-9"
                        && nu.ToString(CultureInfo.InvariantCulture) == "17";
                }

                public static bool SymbolicIntFormattingIsNonEmpty(int x, nint nx)
                {
                    Spec.Ensures<bool>(r => r);
                    return x.ToString(CultureInfo.InvariantCulture).Length >= 1
                        && nx.ToString(CultureInfo.InvariantCulture).Length >= 1;
                }
            """);

        await CheckClean(source);
    }

    [Fact]
    public async Task Formatting_DecimalGeneral_NonDeterministic_IsRefuted()
    {
        var source = Wrap("""
                public static bool EqualDecimalsSameGeneralString(decimal a, decimal b)
                {
                    Spec.Requires(a == b);
                    Spec.Ensures<bool>(r => r);
                    return a.ToString(CultureInfo.InvariantCulture) == b.ToString(CultureInfo.InvariantCulture);
                }
            """);

        await CheckExpecting(source, "VER102");
    }

    [Fact]
    public async Task Formatting_DecimalFixedPrecision_IsDeterministicAndBounded()
    {
        var source = Wrap("""
                public static bool EqualDecimalsSameF2String(decimal a, decimal b)
                {
                    Spec.Requires(a == b);
                    Spec.Ensures<bool>(r => r);
                    var sa = a.ToString("F2", CultureInfo.InvariantCulture);
                    var sb = b.ToString("F2", CultureInfo.InvariantCulture);
                    return sa == sb && sa.Length >= 4 && 1.5m.ToString("F2", CultureInfo.InvariantCulture) == "1.50";
                }
            """);

        await CheckClean(source);
    }

    [Fact]
    public async Task Formatting_CalendarGuidTimeSpan_ExactAndBoundedLengths_AndRefusedKindSensitiveFormats()
    {
        var cleanSource = Wrap("""
                public static bool CalendarAndGuidFormatting(
                    DateOnly d,
                    TimeOnly t,
                    DateTime dt,
                    DateTimeOffset dto,
                    TimeSpan ts,
                    Guid g)
                {
                    Spec.Ensures<bool>(r => r);
                    var gd = g.ToString("D");
                    var gn = g.ToString("N");
                    var gb = g.ToString("B");
                    var dStr = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    var tO = t.ToString("O", CultureInfo.InvariantCulture);
                    var tHms = t.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                    var dtS = dt.ToString("s", CultureInfo.InvariantCulture);
                    var dtoO = dto.ToString("O", CultureInfo.InvariantCulture);
                    var tsC = ts.ToString("c", CultureInfo.InvariantCulture);
                    return gd.Length == 36
                        && gn.Length == 32
                        && gb.Length == 38
                        && dStr.Length == 10
                        && tO.Length == 16
                        && tHms.Length == 8
                        && dtS.Length == 19
                        && dtoO.Length == 33
                        && tsC.Length >= 8
                        && new DateOnly(2024, 1, 5).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) == "2024-01-05"
                        && Guid.Empty.ToString("D") == "00000000-0000-0000-0000-000000000000";
                }
            """);

        await CheckClean(cleanSource);

        foreach (var badFmt in new[] { "O", "R", "u" })
        {
            var refusedSource = Wrap($$"""
                    public static string BadDateTimeFormat(DateTime dt) =>
                        dt.ToString("{{badFmt}}", CultureInfo.InvariantCulture);
                """);
            await CheckExpecting(refusedSource, "VER006");
        }
    }

    // Soundness review of #234: each claim below is false on some runtime, time zone or year, so none may be proved.
    [Theory]
    // .NET 11 reads hour 24 as midnight of the next day; .NET 8 to 10 reject it.
    [InlineData("DateTime.TryParseExact(\"2024-01-05T24:00:00\", \"s\", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)")]
    [InlineData("!DateTime.TryParseExact(\"2024-01-05T24:00:00\", \"s\", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)")]
    [InlineData("TimeOnly.TryParse(\"24:00\", CultureInfo.InvariantCulture, out _)")]
    [InlineData("!TimeOnly.TryParse(\"24:00\", CultureInfo.InvariantCulture, out _)")]
    [InlineData("!TimeOnly.TryParseExact(\"24:00\", \"HH:mm\", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)")]
    [InlineData("!DateOnly.TryParse(\"2024-01-05T24:00:00\", CultureInfo.InvariantCulture, out _)")]
    [InlineData("!DateTime.TryParse(\"2024-01-05T24:00:00\", CultureInfo.InvariantCulture, DateTimeStyles.NoCurrentDateDefault | DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out _)")]
    // A date without a year takes the current year: 29 February parses only in a leap year.
    [InlineData("!DateOnly.TryParse(\"02/29\", CultureInfo.InvariantCulture, out _)")]
    [InlineData("!DateOnly.TryParse(\"Feb 29\", CultureInfo.InvariantCulture, out _)")]
    [InlineData("!DateTime.TryParse(\"Feb 29\", CultureInfo.InvariantCulture, DateTimeStyles.NoCurrentDateDefault | DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out _)")]
    // "O" and "K" without an offset in the text take the local time zone's offset.
    [InlineData("DateTimeOffset.TryParseExact(\"2024-01-05T09:05:03.0000000\", \"O\", CultureInfo.InvariantCulture, DateTimeStyles.None, out var v) && v.Offset == TimeSpan.Zero")]
    [InlineData("DateTimeOffset.TryParseExact(\"2024-01-05T09:05:03\", \"yyyy-MM-ddTHH:mm:ssK\", CultureInfo.InvariantCulture, DateTimeStyles.None, out var v) && v.Offset == TimeSpan.Zero")]
    public async Task ConstantParse_RuntimeClockOrZoneDependentText_IsNotFolded(string claim)
    {
        var source = Wrap($$"""
                public static bool Claim()
                {
                    Spec.Ensures<bool>(r => r);
                    return {{claim}};
                }
            """);

        await CheckExpecting(source, "VER102");
    }

    // Culture-, clock- and zone-dependent forms stay refused: no provider (current culture), CurrentCulture, a null provider,
    // a style that reads the local zone or today's date, decimal "G", and formats with a culture part, Kind or an offset.
    [Theory]
    [InlineData("decimal.TryParse(s, out var v)")]
    [InlineData("decimal.TryParse(s, CultureInfo.CurrentCulture, out var v)")]
    [InlineData("decimal.TryParse(s, null, out var v)")]
    [InlineData("decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var v)")]
    [InlineData("DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var v)")]
    [InlineData("DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var v)")]
    [InlineData("DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var v)")]
    [InlineData("DateTime.TryParseExact(s, \"MMM dd yyyy\", CultureInfo.InvariantCulture, DateTimeStyles.None, out var v)")]
    [InlineData("DateTime.TryParseExact(s, \"yyyy-MM-dd hh:mm tt\", CultureInfo.InvariantCulture, DateTimeStyles.None, out var v)")]
    [InlineData("DateTime.TryParseExact(s, \"s\", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var v)")]
    [InlineData("DateOnly.TryParse(s, out var v)")]
    [InlineData("TimeSpan.TryParse(s, out var v)")]
    [InlineData("s == 1m.ToString(\"G\", CultureInfo.InvariantCulture)")]
    [InlineData("s == 1m.ToString()")]
    [InlineData("s == 1.ToString()")]
    [InlineData("s == DateTime.MinValue.ToString(\"o\", CultureInfo.InvariantCulture)")]
    [InlineData("s == DateTime.MinValue.ToString(\"%K\", CultureInfo.InvariantCulture)")]
    [InlineData("s == DateTime.MinValue.ToString(\"MM/dd/yyyy\", CultureInfo.InvariantCulture)")]
    [InlineData("s == DateTime.MinValue.ToString(\"MMMM\", CultureInfo.InvariantCulture)")]
    [InlineData("s == DateTime.MinValue.ToString(\"s\", CultureInfo.CurrentCulture)")]
    [InlineData("s == Guid.Empty.ToString(\"X\")")]
    [InlineData("s == TimeSpan.Zero.ToString(\"G\", CultureInfo.InvariantCulture)")]
    public async Task CultureClockOrZoneDependentForms_AreRefused(string expression)
    {
        var source = Wrap($$"""
                public static bool Use(string s) => {{expression}};
            """);

        await CheckExpecting(source, "VER006");
    }

    // DateTimeOffset.TryParse throws ArgumentException for DateTimeStyles.NoCurrentDateDefault on .NET 8 to 11, and with any
    // other style a text without a date or offset reads the clock or the local time zone: it stays refused.
    [Fact]
    public async Task DateTimeOffsetTryParse_IsRefused()
    {
        var source = Wrap("""
                public static bool Parse(string s) =>
                    DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.NoCurrentDateDefault | DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out _);
            """);

        await CheckExpecting(source, "VER006");
    }

    private static async Task CheckClean(string source)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.Empty(diags.Where(d => d.Id == "AD0001" || d.Id == "VER104" || d.Severity == DiagnosticSeverity.Error));
    }

    private static async Task CheckExpecting(string source, string expectedId)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.DoesNotContain(diags, d => d.Id == "AD0001" || d.Id == "VER104");
        Assert.Contains(diags, d => d.Id == expectedId);
    }
}
