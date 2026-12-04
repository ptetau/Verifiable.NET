using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #200: the calendar model of <c>TimeOnly</c>, the Gregorian components and arithmetic of <c>DateOnly</c>, <c>DateTime</c>
/// and <c>DateTimeOffset</c>, the symbolic constructors with their range obligations, and the remaining <c>TimeSpan</c> members.
/// Each case is a method whose postcondition the analyzer must prove (a fact .NET guarantees on every runtime), or one it must
/// reject (a false claim, or a call that can throw). The ambient clocks and the local time zone stay refused.
/// </summary>
public class CalendarModelTests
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

    private static string Show(Diagnostic[] d) => string.Join("\n", d.Select(x => $"{x.Id} ({x.Severity}): {x.GetMessage()}"));

    private static async Task Proved(string body)
    {
        var diags = await Analyze(body);
        Assert.True(diags.All(d => d.Severity != DiagnosticSeverity.Error && d.Id != "AD0001"), Show(diags));
    }

    private static async Task Rejected(string body, params string[] ids)
    {
        var diags = await Analyze(body);
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER103" or "VER104");
        Assert.True(diags.Any(d => d.Severity == DiagnosticSeverity.Error && (ids.Length == 0 || ids.Contains(d.Id))), Show(diags));
    }

    // ---- Solver cost: a proof of the calendar parts must stay cheap (#200). Each runs under a fifth of the default budget
    // (VerifiableZ3Rlimit 5,000,000 steps): reading the hour of a DateTime built from (h, m, s) once took over 10 million steps
    // (division of a sum of multiples of 36000000000), and February 29 with AddYears almost 7 million.

    [Theory]
    [InlineData("public static int M(int h, int mi, int s) { Spec.Requires(h >= 0 && h < 24 && mi >= 0 && mi < 60 && s >= 0 && s < 60); Spec.Ensures<int>(r => r == h * 3600 + mi * 60 + s); var t = new DateTime(2000, 2, 29, h, mi, s); return t.Hour * 3600 + t.Minute * 60 + t.Second; }", true)]
    [InlineData("public static int M(int h, int mi, int s) { Spec.Requires(h >= 0 && h < 24 && mi >= 0 && mi < 60 && s >= 0 && s < 60); Spec.Ensures<int>(r => r == h * 3600 + mi * 60 + s); var t = new TimeOnly(h, mi, s); return t.Hour * 3600 + t.Minute * 60 + t.Second; }", true)]
    [InlineData("public static int M(int y, int m) { Spec.Requires(y >= 1 && y <= 9998 && m >= 1 && m <= 12); Spec.Ensures<int>(r => r == m % 12 + 1); return new DateTime(y, m, 1).AddMonths(1).Month; }", true)]
    [InlineData("public static int M(int y, int mi) { Spec.Requires(y >= 1 && y <= 9999 && mi >= 0 && mi < 60); Spec.Ensures<int>(r => r == y); return new DateTimeOffset(y, 6, 30, 23, mi, 0, TimeSpan.FromHours(-2)).Year; }", true)]
    [InlineData("public static bool M(int y, int m, int d) { Spec.Requires(y >= 1 && y <= 9998 && m >= 1 && m <= 12 && d >= 1 && d <= DateTime.DaysInMonth(y, m)); Spec.Ensures<bool>(r => r); var x = new DateOnly(y, m, d); return x.AddYears(1).AddYears(-1) == x; }", false)]
    [InlineData("public static int M(int y, int m, int d) { Spec.Requires(y >= 1 && y <= 9998 && m >= 1 && m <= 12 && d >= 1 && d <= DateTime.DaysInMonth(y, m)); Spec.Ensures<int>(r => r == d); return new DateOnly(y, m, d).AddMonths(1).Day; }", false)]
    public async Task CalendarParts_AreDecidedWithinAFifthOfTheBudget(string body, bool proved)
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
        var props = new System.Collections.Generic.Dictionary<string, string> { ["build_property.VerifiableZ3Rlimit"] = "5000000" };
        var diags = (await AnalyzerTestHarness.AnalyzeOnPlatformAsync(source, Platform.AnyCpu, props, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer())).ToArray();
        Assert.DoesNotContain(diags, d => d.Id is "VER103" or "AD0001" or "VER101" or "VER104");
        Assert.True(proved == diags.All(d => d.Severity != DiagnosticSeverity.Error), Show(diags));
    }

    // ---- TimeOnly

    [Theory]
    [InlineData("public static int M(int h, int m) { Spec.Requires(h >= 0 && h < 24 && m >= 0 && m < 60); Spec.Ensures<int>(r => r == h); return new TimeOnly(h, m).Hour; }")]
    [InlineData("public static int M(int h, int m, int s) { Spec.Requires(h >= 0 && h < 24 && m >= 0 && m < 60 && s >= 0 && s < 60); Spec.Ensures<int>(r => r == s); return new TimeOnly(h, m, s).Second; }")]
    [InlineData("public static int M(int ms, int us) { Spec.Requires(ms >= 0 && ms < 1000 && us >= 0 && us < 1000); Spec.Ensures<int>(r => r == us); return new TimeOnly(23, 59, 59, ms, us).Microsecond; }")]
    [InlineData("public static long M(long t) { Spec.Requires(t >= 0 && t < TimeSpan.TicksPerDay); Spec.Ensures<long>(r => r == t); return new TimeOnly(t).Ticks; }")]
    [InlineData("public static bool M(TimeOnly t) { Spec.Ensures<bool>(r => r); return t.Hour < 24 && t.Minute < 60 && t.Nanosecond % 100 == 0 && t.Nanosecond < 1000; }")]
    [InlineData("public static bool M(TimeOnly t) { Spec.Ensures<bool>(r => r); return t >= TimeOnly.MinValue && t <= TimeOnly.MaxValue; }")]
    [InlineData("public static int M() { Spec.Ensures<int>(r => r == 1); return new TimeOnly(23, 0).Add(TimeSpan.FromHours(2)).Hour; }")]
    [InlineData("public static int M() { Spec.Ensures<int>(r => r == 23); return new TimeOnly(1, 0).Add(TimeSpan.FromHours(-2)).Hour; }")]
    [InlineData("public static int M() { Spec.Ensures<int>(r => r == 3); return new TimeOnly(22, 0).AddHours(5).Hour; }")]
    [InlineData("public static int M() { Spec.Ensures<int>(r => r == 59); return new TimeOnly(0, 0).AddMinutes(-1).Minute; }")]
    [InlineData("public static bool M(TimeOnly t, int h) { Spec.Requires(h >= 0 && h <= 1000); Spec.Ensures<bool>(r => r); return t.AddHours(h) >= TimeOnly.MinValue; }")]
    [InlineData("public static bool M(TimeOnly t, int h) { Spec.Ensures<bool>(r => r); return t.AddHours(h) <= TimeOnly.MaxValue; }")]
    [InlineData("public static bool M() { Spec.Ensures<bool>(r => r); return new TimeOnly(0, 30).IsBetween(new TimeOnly(23, 0), new TimeOnly(1, 0)); }")]
    [InlineData("public static bool M() { Spec.Ensures<bool>(r => !r); return new TimeOnly(1, 0).IsBetween(new TimeOnly(23, 0), new TimeOnly(1, 0)); }")]
    [InlineData("public static bool M(TimeOnly t) { Spec.Ensures<bool>(r => !r); return t.IsBetween(t, t); }")]
    [InlineData("public static bool M(TimeOnly a, TimeOnly b) { Spec.Ensures<bool>(r => r); return a - b >= TimeSpan.Zero && a - b < TimeSpan.FromDays(1); }")]
    [InlineData("public static bool M(TimeOnly a, TimeOnly b) { Spec.Ensures<bool>(r => r); return b.Add(a - b) == a; }")]
    [InlineData("public static long M() { Spec.Ensures<long>(r => r == 23 * TimeSpan.TicksPerHour); return (new TimeOnly(1, 0) - new TimeOnly(2, 0)).Ticks; }")]
    [InlineData("public static bool M(TimeOnly t) { Spec.Ensures<bool>(r => r); return TimeOnly.FromTimeSpan(t.ToTimeSpan()) == t; }")]
    [InlineData("public static int M(DateTime d) { Spec.Ensures<int>(r => r == d.Hour); return TimeOnly.FromDateTime(d).Hour; }")]
    [InlineData("public static int M(TimeOnly a, TimeOnly b) { Spec.Ensures<int>(r => (r < 0) == (a < b)); return a.CompareTo(b); }")]
    [InlineData("public static bool M(TimeOnly a) { Spec.Ensures<bool>(r => !r); return a.Equals((object)5); }")]
    public async Task TimeOnly_IsProved(string body) => await Proved(body);

    [Theory]
    [InlineData("public static TimeOnly M(int h) => new TimeOnly(h, 0);", "VER102")]
    [InlineData("public static TimeOnly M() => new TimeOnly(24, 0);", "VER102")]
    [InlineData("public static TimeOnly M() => new TimeOnly(0, 0, 0, 0, 1000);", "VER102")]
    [InlineData("public static TimeOnly M(long t) { Spec.Requires(t >= 0); return new TimeOnly(t); }", "VER102")]
    [InlineData("public static TimeOnly M(TimeSpan s) => TimeOnly.FromTimeSpan(s);", "VER102")]
    [InlineData("public static bool M(TimeOnly a, TimeOnly b) { Spec.Ensures<bool>(r => r); return a - b == -(b - a); }", "VER102")]
    [InlineData("public static bool M(TimeOnly t) { Spec.Ensures<bool>(r => r); return t.AddHours(1) > t; }", "VER102")]
    [InlineData("public static bool M(TimeOnly t, int h) { Spec.Ensures<bool>(r => r); return t.AddHours(h).Minute == t.Minute; }", "VER102")]
    [InlineData("public static TimeOnly M(TimeOnly t, double h) => t.AddHours(h);", "VER006", "VER101")]
    [InlineData("public static bool M(TimeOnly t) { Spec.Ensures<bool>(r => r || !r); return t.AddHours(1e300) == t; }", "VER101")]
    [InlineData("public static TimeOnly M(TimeOnly t) => t.AddMinutes(double.NaN);", "VER006")]
    [InlineData("public static bool M() { Spec.Ensures<bool>(r => r); return new TimeOnly(2, 0).IsBetween(new TimeOnly(1, 0), new TimeOnly(2, 0)); }", "VER102")]
    public async Task TimeOnly_IsRejected(string body, params string[] ids) => await Rejected(body, ids);

    // ---- DateOnly, DateTime: Gregorian components and arithmetic

    [Theory]
    [InlineData("public static bool M() { Spec.Ensures<bool>(r => r); return !DateTime.IsLeapYear(1900) && DateTime.IsLeapYear(2000) && DateTime.IsLeapYear(2024) && !DateTime.IsLeapYear(2023); }")]
    [InlineData("public static int M() { Spec.Ensures<int>(r => r == 28); return DateTime.DaysInMonth(1900, 2); }")]
    [InlineData("public static int M() { Spec.Ensures<int>(r => r == 29); return DateTime.DaysInMonth(2000, 2); }")]
    [InlineData("public static int M(int y, int m) { Spec.Requires(y >= 1 && y <= 9999 && m >= 1 && m <= 12); Spec.Ensures<int>(r => r >= 28 && r <= 31); return DateTime.DaysInMonth(y, m); }")]
    [InlineData("public static int M() { Spec.Ensures<int>(r => r == 28); return new DateOnly(2021, 1, 31).AddMonths(1).Day; }")]
    [InlineData("public static int M() { Spec.Ensures<int>(r => r == 29); return new DateOnly(2020, 1, 31).AddMonths(1).Day; }")]
    [InlineData("public static bool M() { Spec.Ensures<bool>(r => r); return new DateTime(2021, 3, 31, 5, 6, 7).AddMonths(-1) == new DateTime(2021, 2, 28, 5, 6, 7); }")]
    [InlineData("public static bool M() { Spec.Ensures<bool>(r => r); return new DateOnly(2020, 2, 29).AddYears(1) == new DateOnly(2021, 2, 28); }")]
    [InlineData("public static bool M() { Spec.Ensures<bool>(r => r); return new DateOnly(2020, 2, 29).AddYears(4) == new DateOnly(2024, 2, 29); }")]
    [InlineData("public static int M(DateOnly d) { Spec.Ensures<int>(r => r >= 1 && r <= 9999); return d.Year; }")]
    [InlineData("public static bool M(DateOnly d) { Spec.Ensures<bool>(r => r); return d.Month >= 1 && d.Month <= 12 && d.Day >= 1 && d.Day <= 31 && d.DayOfYear >= 1 && d.DayOfYear <= 366; }")]
    [InlineData("public static bool M(int y, int m, int d) { Spec.Requires(y >= 1 && y <= 9999 && m >= 1 && m <= 12 && d >= 1 && d <= 28); Spec.Ensures<bool>(r => r); var x = new DateOnly(y, m, d); return x.Year == y && x.Month == m && x.Day == d; }")]
    [InlineData("public static DateOnly M(int y, int m, int d) { Spec.Requires(y >= 1 && y <= 9999 && m >= 1 && m <= 12 && d >= 1 && d <= DateTime.DaysInMonth(y, m)); return new DateOnly(y, m, d); }")]
    [InlineData("public static int M(DateTime t) { Spec.Ensures<int>(r => r == t.Minute); return new DateTime(2000, 1, 1, t.Hour, t.Minute, t.Second).Minute; }")]
    [InlineData("public static int M() { Spec.Ensures<int>(r => r == 366); return new DateTime(2020, 12, 31).DayOfYear; }")]
    [InlineData("public static bool M(DateTime t) { Spec.Ensures<bool>(r => r); return t.Hour < 24 && t.Millisecond < 1000 && t.Microsecond < 1000 && t.Nanosecond < 1000; }")]
    [InlineData("public static int M(int birthYear, DateOnly today) { Spec.Requires(birthYear >= 1 && birthYear <= today.Year); Spec.Ensures<int>(r => r >= 0); return today.Year - birthYear; }")]
    [InlineData("public static bool M(DateOnly d) { Spec.Ensures<bool>(r => r); return DateOnly.FromDateTime(d.ToDateTime(new TimeOnly(13, 0))) == d; }")]
    [InlineData("public static int M(DateOnly d, TimeOnly t) { Spec.Ensures<int>(r => r == t.Hour); return d.ToDateTime(t).Hour; }")]
    [InlineData("public static DateOnly M(DateOnly d) { Spec.Requires(d.Year < 9999); return d.AddMonths(1); }")]
    [InlineData("public static DateTime M(DateTime d, int k) { Spec.Requires(d.Year >= 2 && d.Year <= 9998 && k >= -12 && k <= 12); return d.AddMonths(k); }")]
    public async Task Gregorian_IsProved(string body) => await Proved(body);

    [Theory]
    [InlineData("public static DateOnly M(int y, int m, int d) => new DateOnly(y, m, d);", "VER102")]
    [InlineData("public static DateOnly M(int y, int m, int d) { Spec.Requires(y >= 1 && y <= 9999 && m >= 1 && m <= 12 && d >= 1 && d <= 30); return new DateOnly(y, m, d); }", "VER102")]
    [InlineData("public static DateOnly M() => new DateOnly(1900, 2, 29);", "VER102")]
    [InlineData("public static DateTime M() => new DateTime(2021, 2, 28, 0, 0, 60);", "VER102")]
    [InlineData("public static DateTime M(int h) { Spec.Requires(h >= 0 && h <= 24); return new DateTime(2021, 2, 28, h, 0, 0); }", "VER102")]
    [InlineData("public static bool M(int y) => DateTime.IsLeapYear(y);", "VER102")]
    [InlineData("public static int M(int m) { Spec.Requires(m >= 0 && m <= 12); return DateTime.DaysInMonth(2000, m); }", "VER102")]
    [InlineData("public static DateOnly M(DateOnly d) => d.AddMonths(1);", "VER102")]
    [InlineData("public static DateTime M(DateTime d) => d.AddYears(-1);", "VER102")]
    [InlineData("public static DateTime M(DateTime d, int k) { Spec.Requires(k >= -120000 && k <= 120000); return d.AddMonths(k); }", "VER102")]
    [InlineData("public static bool M() { Spec.Ensures<bool>(r => r); return new DateOnly(2021, 1, 31).AddMonths(1).Day == 31; }", "VER102")]
    [InlineData("public static bool M(DateOnly d) { Spec.Requires(d.Year < 9999); Spec.Ensures<bool>(r => r); return d.AddMonths(1).Day == d.Day; }", "VER102")]
    [InlineData("public static bool M(DateOnly d) { Spec.Requires(d.Year > 1); Spec.Ensures<bool>(r => r); return d.AddYears(-1).AddYears(1) == d; }", "VER102")]
    [InlineData("public static bool M(DateOnly d) { Spec.Ensures<bool>(r => r); return d.DayOfYear <= 365; }", "VER102")]
    public async Task Gregorian_IsRejected(string body, params string[] ids) => await Rejected(body, ids);

    // ---- DateTimeOffset

    [Theory]
    [InlineData("public static long M() { Spec.Ensures<long>(r => r == 0); return DateTimeOffset.FromUnixTimeSeconds(-62135596800L).UtcTicks; }")]
    [InlineData("public static long M(long s) { Spec.Requires(s >= 0 && s <= 253402300799L); Spec.Ensures<long>(r => r == s); return DateTimeOffset.FromUnixTimeSeconds(s).ToUnixTimeSeconds(); }")]
    [InlineData("public static long M(long ms) { Spec.Requires(ms >= -62135596800000L && ms <= 253402300799999L); Spec.Ensures<long>(r => r == ms); return DateTimeOffset.FromUnixTimeMilliseconds(ms).ToUnixTimeMilliseconds(); }")]
    [InlineData("public static bool M(DateTimeOffset d) { Spec.Ensures<bool>(r => r); return d.ToOffset(TimeSpan.Zero) == d && d.ToOffset(TimeSpan.Zero).Offset == TimeSpan.Zero; }")]
    [InlineData("public static bool M(DateTimeOffset d) { Spec.Ensures<bool>(r => r); return d.UtcDateTime == d.ToOffset(TimeSpan.Zero).DateTime; }")]
    [InlineData("public static int M() { Spec.Ensures<int>(r => r == 2020); return new DateTimeOffset(2020, 12, 31, 23, 0, 0, TimeSpan.FromHours(-2)).Year; }")]
    [InlineData("public static int M() { Spec.Ensures<int>(r => r == 2021); return new DateTimeOffset(2020, 12, 31, 23, 0, 0, TimeSpan.FromHours(-2)).UtcDateTime.Year; }")]
    [InlineData("public static DateTimeOffset M(long t, int h) { Spec.Requires(t >= 15 * TimeSpan.TicksPerHour && t <= DateTime.MaxValue.Ticks - 15 * TimeSpan.TicksPerHour && h >= -14 && h <= 14); return new DateTimeOffset(t, TimeSpan.FromHours(h)); }")]
    [InlineData("public static int M() { Spec.Ensures<int>(r => r == 28); return new DateTimeOffset(2021, 1, 31, 0, 0, 0, TimeSpan.FromHours(3)).AddMonths(1).Day; }")]
    [InlineData("public static bool M(DateTimeOffset d) { Spec.Ensures<bool>(r => r); return d.Hour == d.DateTime.Hour && d.Offset == d.DateTime - d.UtcDateTime; }")]
    public async Task DateTimeOffset_IsProved(string body) => await Proved(body);

    [Theory]
    [InlineData("public static DateTimeOffset M(long t, TimeSpan o) { Spec.Requires(t >= 0 && t <= DateTime.MaxValue.Ticks); return new DateTimeOffset(t, o); }", "VER102")]
    [InlineData("public static DateTimeOffset M() => new DateTimeOffset(0L, TimeSpan.FromHours(1));", "VER102")]
    [InlineData("public static DateTimeOffset M() => new DateTimeOffset(DateTime.MaxValue.Ticks, TimeSpan.FromHours(-1));", "VER102")]
    [InlineData("public static DateTimeOffset M() => new DateTimeOffset(1000000000000L, TimeSpan.FromSeconds(30));", "VER102")]
    [InlineData("public static DateTimeOffset M() => new DateTimeOffset(1000000000000L, TimeSpan.FromHours(15));", "VER102")]
    [InlineData("public static DateTimeOffset M(DateTimeOffset d) => d.ToOffset(TimeSpan.FromHours(1));", "VER102")]
    [InlineData("public static DateTimeOffset M(long s) => DateTimeOffset.FromUnixTimeSeconds(s);", "VER102")]
    [InlineData("public static DateTimeOffset M(DateTimeOffset d) => d.AddYears(1);", "VER102")]
    [InlineData("public static bool M(DateTimeOffset d) { Spec.Ensures<bool>(r => r); return d.Year == d.UtcDateTime.Year; }", "VER102")]
    [InlineData("public static DateTime M(DateTimeOffset d) => d.LocalDateTime;", "VER004", "VER006")]
    [InlineData("public static DateTimeOffset M(DateTimeOffset d) => d.ToLocalTime();", "VER004", "VER006")]
    [InlineData("public static DateTimeOffset M(DateTime d) => d;", "VER006", "VER101")]
    [InlineData("public static DateTime M(DateTime d) => d.ToLocalTime();", "VER004", "VER006")]
    [InlineData("public static DateTime M(DateTime d) => d.ToUniversalTime();", "VER004", "VER006")]
    [InlineData("public static DateTime M() => DateTime.UtcNow;", "VER004")]
    [InlineData("public static DateOnly M() => DateOnly.FromDateTime(DateTime.Today);", "VER004")]
    [InlineData("public static DateTimeOffset M() => DateTimeOffset.Now;", "VER004")]
    [InlineData("public static DateTimeOffset M(DateTime d) => new DateTimeOffset(d);", "VER006", "VER101")]
    [InlineData("public static DateTimeOffset M(DateTime d) => new DateTimeOffset(d, TimeSpan.Zero);", "VER006", "VER101")]
    public async Task DateTimeOffset_IsRejected(string body, params string[] ids) => await Rejected(body, ids);

    // ---- TimeSpan

    [Theory]
    [InlineData("public static int M() { Spec.Ensures<int>(r => r == -567); return TimeSpan.FromTicks(-12345678).Microseconds; }")]
    [InlineData("public static int M() { Spec.Ensures<int>(r => r == -700); return TimeSpan.FromTicks(-12345677).Nanoseconds; }")]
    [InlineData("public static double M() { Spec.Ensures<double>(r => r == 0.3); return TimeSpan.FromTicks(3).TotalMicroseconds; }")]
    [InlineData("public static double M() { Spec.Ensures<double>(r => r == 300.0); return TimeSpan.FromTicks(3).TotalNanoseconds; }")]
    [InlineData("public static long M() { Spec.Ensures<long>(r => r == 15); return TimeSpan.FromMicroseconds(1.55).Ticks; }")]
    [InlineData("public static long M(int us) { Spec.Ensures<long>(r => r == us * 10L); return TimeSpan.FromMicroseconds(us).Ticks; }")]
    [InlineData("public static long M() { Spec.Ensures<long>(r => r == 2); return TimeSpan.FromTicks(5).Multiply(0.5).Ticks; }")]
    [InlineData("public static long M() { Spec.Ensures<long>(r => r == 4); return TimeSpan.FromTicks(7).Divide(2.0).Ticks; }")]
    [InlineData("public static double M() { Spec.Ensures<double>(r => r == 1.5); return TimeSpan.FromTicks(3).Divide(TimeSpan.FromTicks(2)); }")]
    [InlineData("public static double M() { Spec.Ensures<double>(r => r == 1.5); return TimeSpan.FromTicks(3) / TimeSpan.FromTicks(2); }")]
    [InlineData("public static bool M() { Spec.Ensures<bool>(r => r); return double.IsPositiveInfinity(TimeSpan.FromTicks(3) / TimeSpan.Zero) && double.IsNaN(TimeSpan.Zero / TimeSpan.Zero); }")]
    [InlineData("public static long M() { Spec.Ensures<long>(r => r == 904820180220L); return TimeSpan.FromDays(1, 2, 3, 4, 5, 6).Ticks + TimeSpan.FromHours(-1, 3).Ticks + TimeSpan.FromMinutes(2, -3, 4, 5).Ticks + TimeSpan.FromSeconds(1, 2, 3).Ticks + TimeSpan.FromMilliseconds(7, 8).Ticks; }")]
    [InlineData("public static TimeSpan M(int d, int h) { Spec.Requires(d >= -10000 && d <= 10000 && h >= -1000000 && h <= 1000000); return TimeSpan.FromDays(d, h); }")]
    public async Task TimeSpan_IsProved(string body) => await Proved(body);

    [Theory]
    [InlineData("public static TimeSpan M(long s) => TimeSpan.FromSeconds(s, 0);", "VER102")]
    [InlineData("public static TimeSpan M() => TimeSpan.FromMilliseconds(0, long.MaxValue);", "VER102")]
    [InlineData("public static TimeSpan M(long us) => TimeSpan.FromMicroseconds(us);", "VER102")]
    [InlineData("public static TimeSpan M() => TimeSpan.MaxValue.Multiply(2.0);", "VER102")]
    [InlineData("public static TimeSpan M(TimeSpan t) => t.Multiply(double.NaN);", "VER102")]
    [InlineData("public static TimeSpan M(TimeSpan t) => t.Divide(0.0);", "VER102")]
    [InlineData("public static TimeSpan M() => TimeSpan.FromMicroseconds(double.NaN);", "VER101")]
    public async Task TimeSpan_IsRejected(string body, params string[] ids) => await Rejected(body, ids);

    /// <summary>
    /// <c>TimeSpan.FromMinutes(double)</c> of a long (how .NET 8 binds <c>FromMinutes(n)</c>): the double product rounds once
    /// n * 1171875 (the odd part of 600000000) passes 2^53, so (long)((double)7686143365 * 6e8) is 512 ticks more than the exact
    /// product. Below the limit the product is exact; above it the model knows only that the result is in range.
    /// </summary>
    [Fact]
    public async Task TimeSpanFromDoubleOfALong_IsExactOnlyBelowTheLimit()
    {
        await Proved("public static long M(long n) { Spec.Requires(n >= -1000000000L && n <= 1000000000L); Spec.Ensures<long>(r => r == n * 600000000L); return TimeSpan.FromMinutes((double)n).Ticks; }");
        await Proved("public static TimeSpan M(long n) { Spec.Requires(n >= 0 && n <= 15000000000L); return TimeSpan.FromMinutes((double)n); }");
        Assert.Equal(4611686019000000512L, System.TimeSpan.FromMinutes((double)7686143365L).Ticks);
        await Rejected("public static long M(long n) { Spec.Requires(n == 7686143365L); Spec.Ensures<long>(r => r == n * 600000000L); return TimeSpan.FromMinutes((double)n).Ticks; }", "VER102");
        Assert.Equal((1L << 53) / 1171875, CalendarArithmetic.ExactProductLimit(600_000_000L));
        Assert.Equal(256204778L, CalendarArithmetic.ExactProductLimit(36_000_000_000L));
    }
}
