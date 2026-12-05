// Wrong: DateTime.MinValue is in year 1, so going back a year throws ArgumentOutOfRangeException.
// @expect: rejected
// @witness: Corpus.Calendar.MinValueAddYears.Back(1)
using System;
using Verifiable.Contracts;

namespace Corpus.Calendar;

[Verifiable]
public static class MinValueAddYears
{
    public static long Back(int years)
    {
        Spec.Requires(years >= 0 && years <= 100, "A small count of years.");
        return DateTime.MinValue.AddYears(-years).Ticks;
    }
}
