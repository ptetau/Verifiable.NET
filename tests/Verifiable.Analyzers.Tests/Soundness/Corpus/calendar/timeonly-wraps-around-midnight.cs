// Wrong: TimeOnly.AddHours wraps around midnight, so 23:00 plus one hour is 00:00, which is earlier.
// @expect: rejected
// @witness: Corpus.Calendar.TimeOnlyWraps.Later(23)
using System;
using Verifiable.Contracts;

namespace Corpus.Calendar;

[Verifiable]
public static class TimeOnlyWraps
{
    public static bool Later(int hour)
    {
        Spec.Requires(hour >= 0 && hour < 24, "An hour of the day.");
        Spec.Ensures<bool>(r => r, "Claims an hour later is always later.");
        var t = new TimeOnly(hour, 0);
        return t.AddHours(1) > t;
    }
}
