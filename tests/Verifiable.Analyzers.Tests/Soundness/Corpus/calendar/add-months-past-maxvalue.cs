// Wrong: December 9999 plus one month is past DateOnly.MaxValue, so AddMonths throws ArgumentOutOfRangeException.
// @expect: rejected
// @witness: Corpus.Calendar.AddMonthsPastMax.NextMonth(9999)
using System;
using Verifiable.Contracts;

namespace Corpus.Calendar;

[Verifiable]
public static class AddMonthsPastMax
{
    public static int NextMonth(int year)
    {
        Spec.Requires(year >= 1 && year <= 9999, "Any year, the last one included.");
        return new DateOnly(year, 12, 1).AddMonths(1).Month;
    }
}
