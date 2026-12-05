using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

public class CalendarArithmeticTests
{
    [Fact]
    public async Task D19_DecimalRound_ProvesScaleInvariantsModesAndBothPostconditionForms()
    {
        const string source = """
            using System;
            using Verifiable.Contracts;

            namespace Sample;

            [Verifiable]
            public static class BillingRules
            {
                public static bool HasTwoDecimalPlaces(decimal amount) => decimal.Round(amount, 2) == amount;

                public static bool SumPreservesTwoDecimalPlaces(decimal a, decimal b)
                {
                    Spec.Requires(HasTwoDecimalPlaces(a) && HasTwoDecimalPlaces(b) && a >= -1000000m && a <= 1000000m && b >= -1000000m && b <= 1000000m);
                    Spec.Ensures<bool>(r => r);
                    return HasTwoDecimalPlaces(a + b);
                }

                public static decimal RoundBothFormsLambda(decimal x)
                {
                    Spec.Ensures<decimal>(r => r == decimal.Round(x, 2));
                    return decimal.Round(x, 2);
                }

                public static decimal RoundBothFormsSpecResult(decimal x)
                {
                    Spec.Ensures(Spec.Result<decimal>() == decimal.Round(x, 2));
                    return decimal.Round(x, 2);
                }

                public static bool CheckRoundingModes()
                {
                    Spec.Ensures<bool>(r => r);
                    return decimal.Round(2.5m, 0) == 2m
                        && decimal.Round(3.5m, 0) == 4m
                        && decimal.Round(-2.5m, 0) == -2m
                        && decimal.Round(-3.5m, 0) == -4m
                        && decimal.Round(2.5m, 0, MidpointRounding.AwayFromZero) == 3m
                        && decimal.Round(-2.5m, 0, MidpointRounding.AwayFromZero) == -3m
                        && HasTwoDecimalPlaces(1.23m)
                        && !HasTwoDecimalPlaces(1.234m);
                }
            }
            """;

        await CheckClean(source);
    }

    [Fact]
    public async Task D19_PureDateOnlyDateTimeDateTimeOffsetTimeSpan_VerifyAndCheckRanges()
    {
        const string source = """
            using System;
            using Verifiable.Contracts;

            namespace Sample;

            [Verifiable]
            public static class ScheduleRules
            {
                public static bool IsPastDue(DateOnly dueDate, DateOnly asOf, int graceDays)
                {
                    Spec.Requires(graceDays >= 0 && graceDays <= DateOnly.MaxValue.DayNumber && dueDate.DayNumber + graceDays <= DateOnly.MaxValue.DayNumber);
                    Spec.Ensures<bool>(r => r == (asOf > dueDate.AddDays(graceDays)));
                    return asOf > dueDate.AddDays(graceDays);
                }

                public static bool DayOfWeekAdvancesBySeven(DateOnly date)
                {
                    Spec.Requires(date.DayNumber + 7 <= DateOnly.MaxValue.DayNumber);
                    Spec.Ensures<bool>(r => r);
                    return date.AddDays(7).DayOfWeek == date.DayOfWeek;
                }

                public static bool DateTimeDifferenceTotalSeconds(DateTime start)
                {
                    Spec.Requires(start.Ticks <= DateTime.MaxValue.Ticks - TimeSpan.TicksPerHour);
                    Spec.Ensures<bool>(r => r);
                    var end = start.AddHours(1);
                    return (end - start).TotalSeconds == 3600.0;
                }

                public static bool DateTimeOffsetDifference(DateTimeOffset start)
                {
                    Spec.Requires(start.UtcTicks <= DateTime.MaxValue.Ticks - TimeSpan.TicksPerDay &&
                                  start.Ticks <= DateTime.MaxValue.Ticks - TimeSpan.TicksPerDay);
                    Spec.Ensures<bool>(r => r);
                    var next = start.AddDays(1);
                    return (next - start).TotalHours == 24.0;
                }
            }
            """;

        await CheckClean(source);
    }

    [Fact]
    public async Task UnboundedDateOnlyAddDays_AndTimeSpanMinValueNegate_AreCaughtAsVER102()
    {
        const string unboundedDate = """
            using System;
            using Verifiable.Contracts;

            namespace Sample;

            [Verifiable]
            public static class UnboundedCalendar
            {
                public static bool UnsafePastDue(DateOnly dueDate, DateOnly asOf, int graceDays)
                {
                    Spec.Requires(graceDays >= 0);
                    Spec.Ensures<bool>(r => r == (asOf > dueDate.AddDays(graceDays)));
                    return asOf > dueDate.AddDays(graceDays);
                }
            }
            """;

        await CheckExpecting(unboundedDate, "VER102");

        const string minTimeSpan = """
            using System;
            using Verifiable.Contracts;

            namespace Sample;

            [Verifiable]
            public static class TimeSpanOverflow
            {
                public static TimeSpan UnsafeNegate(TimeSpan ts) => -ts;
            }
            """;

        await CheckExpecting(minTimeSpan, "VER102");
    }

    [Fact]
    public async Task AmbientClockReads_StillFailGatekeeperWithVER004()
    {
        const string source = """
            using System;
            using Verifiable.Contracts;

            namespace Sample;

            [Verifiable]
            public static class ClockCalls
            {
                public static DateTime BadNow() => DateTime.Now;
                public static DateTime BadToday() => DateTime.Today;
                public static DateTimeOffset BadOffsetNow() => DateTimeOffset.UtcNow;
            }
            """;

        var diags = await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer());
        Assert.Equal(3, diags.Count(d => d.Id == "VER004"));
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

    private static readonly long[] UnitScales = { 864_000_000_000L, 36_000_000_000L, 600_000_000L, 10_000_000L, 10_000L };

    private static long DateTimeAdd(int unit, double value)
    {
        var start = new System.DateTime(1_500_000_000_000_000_000L);
        var end = unit switch
        {
            0 => start.AddDays(value),
            1 => start.AddHours(value),
            2 => start.AddMinutes(value),
            3 => start.AddSeconds(value),
            _ => start.AddMilliseconds(value)
        };
        return end.Ticks - start.Ticks;
    }

    private static long TimeSpanFrom(int unit, double value) => unit switch
    {
        0 => System.TimeSpan.FromDays(value).Ticks,
        1 => System.TimeSpan.FromHours(value).Ticks,
        2 => System.TimeSpan.FromMinutes(value).Ticks,
        3 => System.TimeSpan.FromSeconds(value).Ticks,
        _ => System.TimeSpan.FromMilliseconds(value).Ticks
    };

    private static bool TryRun(System.Func<long> f, out long value)
    {
        try { value = f(); return true; }
        catch (System.Exception e) when (e is System.ArgumentOutOfRangeException or System.OverflowException) { value = 0; return false; }
    }

    [Fact]
    public void ConstantTicks_MatchTheRuntime_ForDateTimeAddAndTimeSpanFrom()
    {
        var rnd = new System.Random(152);
        var values = new System.Collections.Generic.List<double> { 0.0001, 0.00015, 0.00005, 1.5, 0.1, 0.3, 1e-7, 5e-8, -0.0001, -1.5, 2.25 };
        for (var k = 0; k < 4000; k++)
        {
            values.Add(rnd.Next(-1_000_000, 1_000_000) / System.Math.Pow(10, rnd.Next(0, 9)));
            values.Add((rnd.NextDouble() - 0.5) * System.Math.Pow(10, rnd.Next(-8, 8)));
            values.Add(rnd.Next(1, 1000) * 0.00005);
        }

        foreach (var value in values)
        {
            for (var unit = 0; unit < UnitScales.Length; unit++)
            {
                var scale = UnitScales[unit];
                // A value the runtime refuses (out of range) is the range obligation's business, not this function's.
                if (CalendarArithmetic.TryConstantTicks(value, scale, dateTimeAdd: true, out var viaAdd) && TryRun(() => DateTimeAdd(unit, value), out var added))
                {
                    Assert.Equal(added, viaAdd);
                }

                if (CalendarArithmetic.TryConstantTicks(value, scale, dateTimeAdd: false, out var viaFrom) && TryRun(() => TimeSpanFrom(unit, value), out var from))
                {
                    Assert.Equal(from, viaFrom);
                }
            }
        }
    }

    [Fact]
    public void ConstantTicks_RejectsNonFiniteAndHugeValues()
    {
        Assert.False(CalendarArithmetic.TryConstantTicks(double.NaN, 10_000_000L, true, out _));
        Assert.False(CalendarArithmetic.TryConstantTicks(double.PositiveInfinity, 10_000_000L, false, out _));
        Assert.False(CalendarArithmetic.TryConstantTicks(1e12, 10_000_000L, false, out _));
        // DateTime.AddMilliseconds throws past 315537897599999 whole milliseconds, even though the tick count still fits.
        Assert.False(CalendarArithmetic.TryConstantTicks(-315537897599999.5, 10_000L, true, out _));
    }

    [Theory]
    [InlineData("r.Equals((object)DateTimeOffset.MinValue)", "VER102")] // false: a DateTimeOffset is never equal to a DateTime
    [InlineData("r.CompareTo((object)5) == 0", "VER101")]               // throws ArgumentException at run time
    [InlineData("TimeSpan.FromSeconds(long.MaxValue, 0).Ticks == 0", "VER102")]  // throws ArgumentOutOfRangeException: the range obligation fails (#200)
    public async Task CalendarObjectAndMultiArgumentOverloads_AreModeledOrRejected(string expression, string expectedId)
    {
        var source = $$"""
            using System;
            using Verifiable.Contracts;

            namespace Sample;

            [Verifiable]
            public static class Clock
            {
                public static bool Check(DateTime r)
                {
                    Spec.Ensures<bool>(x => x == true);
                    return {{expression}};
                }
            }
            """;

        var diags = await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.DoesNotContain(diags, d => d.Id == "AD0001" || d.Id == "VER104");
        Assert.Contains(diags, d => d.Id == expectedId);
    }
}
