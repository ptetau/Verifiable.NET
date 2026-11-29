// A value table whose rows change on a leap day. Callers prove the row in force on each side of every boundary.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Dated;

[ValueTable("2024-01-01", 1)]
[ValueTable("2024-02-29", 2)]
[ValueTable("2024-03-01", 3, To = "2024-12-31")]
public static partial class R3LeapRate { }

[Verifiable]
public static class R3LeapCaller
{
    public static int Feb28()
    {
        Spec.Ensures<int>(r => r == 1, "The first row runs to the day before the leap day.");
        return R3LeapRate.For(new DateOnly(2024, 2, 28));
    }

    public static int Feb29()
    {
        Spec.Ensures<int>(r => r == 2, "The leap-day row covers one day.");
        return R3LeapRate.For(new DateOnly(2024, 2, 29));
    }

    public static int Mar1()
    {
        Spec.Ensures<int>(r => r == 3, "The last row starts on 1 March.");
        return R3LeapRate.For(new DateOnly(2024, 3, 1));
    }

    public static int LastDay()
    {
        Spec.Ensures<int>(r => r == 3, "The last row runs to its `To` date.");
        return R3LeapRate.For(new DateOnly(2024, 12, 31));
    }

    public static int ByDayNumber(int day)
    {
        Spec.Requires(day >= R3LeapRate.FirstDayNumber && day <= R3LeapRate.LastDayNumber, "A day the table covers.");
        Spec.Ensures<int>(r => r >= 1 && r <= 3, "One of the three rows.");
        return R3LeapRate.For(DateOnly.FromDayNumber(day));
    }
}
