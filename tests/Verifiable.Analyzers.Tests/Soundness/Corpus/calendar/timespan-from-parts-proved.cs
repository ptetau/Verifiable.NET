// Correct: the multi-part TimeSpan.From* overloads sum their parts exactly, and the sub-millisecond parts read back.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Calendar;

[Verifiable]
public static class FromPartsProved
{
    public static long Ticks(int hours, int minutes, int seconds)
    {
        Spec.Requires(hours >= -1000000 && hours <= 1000000 && minutes >= -1000000 && minutes <= 1000000 && seconds >= -1000000 && seconds <= 1000000, "Moderate parts.");
        Spec.Ensures<long>(r => r == hours * 36000000000L + minutes * 600000000L + seconds * 10000000L, "Exact ticks.");
        return TimeSpan.FromHours(hours, minutes, seconds).Ticks;
    }

    public static int Micro(int microseconds)
    {
        Spec.Requires(microseconds >= 0 && microseconds < 1000, "Below a millisecond.");
        Spec.Ensures<int>(r => r == microseconds, "Read back.");
        return TimeSpan.FromMicroseconds(microseconds).Microseconds;
    }
}
