// Correct: TimeOnly arithmetic is modulo one day, forwards and backwards.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Calendar;

[Verifiable]
public static class TimeOnlyWrapsProved
{
    public static int HourAfter(int hour, int hours)
    {
        Spec.Requires(hour >= 0 && hour < 24 && hours >= 0 && hours < 24, "An hour of the day and a count below a day.");
        Spec.Ensures<int>(r => r == (hour + hours < 24 ? hour + hours : hour + hours - 24), "Wraps past midnight.");
        return new TimeOnly(hour, 30).AddHours(hours).Hour;
    }

    public static int HourBefore(int hour, int hours)
    {
        Spec.Requires(hour >= 0 && hour < 24 && hours >= 0 && hours < 24, "An hour of the day and a count below a day.");
        Spec.Ensures<int>(r => r == (hour >= hours ? hour - hours : hour - hours + 24), "Wraps back past midnight.");
        return new TimeOnly(hour, 30).Add(TimeSpan.FromHours(-hours)).Hour;
    }

    public static long Elapsed(int fromHour, int toHour)
    {
        Spec.Requires(fromHour >= 0 && fromHour < 24 && toHour >= 0 && toHour < 24, "Hours of the day.");
        Spec.Ensures<long>(r => r >= 0 && r < TimeSpan.TicksPerDay, "Going forward from one time to the other takes less than a day.");
        return (new TimeOnly(toHour, 0) - new TimeOnly(fromHour, 0)).Ticks;
    }
}
