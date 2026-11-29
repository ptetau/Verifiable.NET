// A correct program: the modelled calendar constructors (constant dates, ticks, hours/minutes/seconds).
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclCtorCalendar
{
    public static bool Ordered(long ticks)
    {
        Spec.Requires(ticks >= 0 && ticks <= 1000, "Early ticks.");
        Spec.Ensures<bool>(r => r, "The constant date is later.");
        var a = new DateTime(ticks);
        var b = new DateTime(2000, 1, 1);
        var d = new DateOnly(2000, 1, 2);
        var span = new TimeSpan(1, 0, 0);
        return a < b && span.Ticks > 0 && d > new DateOnly(2000, 1, 1);
    }
}
