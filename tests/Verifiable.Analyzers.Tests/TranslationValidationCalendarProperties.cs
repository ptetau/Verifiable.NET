using System.Collections.Generic;
using GalaxyCheck;
using Verifiable.Analyzers.Tests.TranslationValidation;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The differential check for the calendar types (#200): generated methods that build <c>DateOnly</c>, <c>DateTime</c>,
/// <c>TimeOnly</c>, <c>TimeSpan</c> and <c>DateTimeOffset</c> values from four integers near the calendar's edges (years 1,
/// 1900, 2000, 9999 and out of range, months 0, 12 and 13, days 28 to 31, hours 23 and 24, offsets of +-14 hours and of 30
/// seconds) and return a number read from them. The analyzer must prove the CLR's result, refute any other, and refute a
/// Precondition or Overflow obligation exactly where the CLR threw. See <see cref="TvCalendarOracle.Check"/>. The facts the
/// model states were also probed on .NET 8, 9, 10 and 11 (docs/manual.md, "Calendar types").
/// </summary>
public class TranslationValidationCalendarProperties
{
    private const int Iterations = 12;

    [Property(Iterations = Iterations, Seed = 7401, ShrinkLimit = 40)]
    public Property Calendar_AnalyzerAgreesWithClr() => TvCalendarProperty.Agrees();

    [Property(Iterations = Iterations, Seed = 7402, ShrinkLimit = 40)]
    public Property Calendar_AnalyzerAgreesWithClr_MoreSeeds() => TvCalendarProperty.Agrees();
}

/// <summary>Pinned calendar programs through the same oracle, at the edges the generator may miss.</summary>
public class TranslationValidationCalendarEdges
{
    [Xunit.Theory]
    [Xunit.InlineData("DateTime.DaysInMonth(a, 2)")]                                       // 1900 is not a leap year, 2000 is
    [Xunit.InlineData("(DateTime.IsLeapYear(a) ? 1 : 0)")]
    [Xunit.InlineData("new DateOnly(a, 1, 31).AddMonths(b).Day")]                          // month-end clamping
    [Xunit.InlineData("new DateOnly(a, 2, 29).AddYears(b).DayNumber")]
    [Xunit.InlineData("new DateTime(a, 12, 31, 23, 59, 59).AddMonths(b).Ticks")]
    [Xunit.InlineData("DateOnly.MaxValue.AddDays(b).DayOfYear")]
    [Xunit.InlineData("DateTime.MinValue.AddYears(b).Year")]
    [Xunit.InlineData("new DateTimeOffset(a, 1, 1, 0, 0, 0, TimeSpan.FromHours(c)).UtcTicks")] // offset bounds, UTC range
    [Xunit.InlineData("new DateTimeOffset(a, 12, 31, 23, 0, 0, TimeSpan.FromHours(c)).ToOffset(TimeSpan.FromHours(d)).Ticks")]
    [Xunit.InlineData("new DateTimeOffset(a, 12, 31, 23, 0, 0, TimeSpan.FromMinutes(c)).Year")]
    [Xunit.InlineData("DateTimeOffset.FromUnixTimeSeconds(a * 100000L).Year")]
    [Xunit.InlineData("new TimeOnly(c, d).AddHours(b).Ticks")]
    [Xunit.InlineData("(new TimeOnly(c, 0) - new TimeOnly(d, 0)).Ticks")]
    [Xunit.InlineData("(new TimeOnly(b, 0).IsBetween(new TimeOnly(c, 0), new TimeOnly(d, 0)) ? 1 : 0)")]
    [Xunit.InlineData("TimeSpan.FromDays(a, b).Ticks")]
    [Xunit.InlineData("TimeSpan.FromMilliseconds(a, b).Microseconds")]
    public void EdgeValues_AnalyzerAgreesWithClr(string result)
    {
        var program = new CProgram($"(long)({result})");
        var inputs = new List<CInput>
        {
            new(1900, 1, 14, -14),
            new(2000, -1, -14, 14),
            new(9999, 1, 15, 0),
            new(1, -1, 1, 23),
            new(2024, 12, 0, 24),
            new(0, 120000, 13, 5),
        };
        var runs = TvCalendarOracle.Execute(program, inputs);
        Xunit.Assert.NotNull(runs); // compiles, so the check below compares something
        Xunit.Assert.Contains(runs!, o => o.Returned);
        var disagreement = TvCalendarOracle.Check(program, inputs);
        Xunit.Assert.True(disagreement is null, disagreement);
    }
}
