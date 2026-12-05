// Correct: FromUnixTimeSeconds and ToUnixTimeSeconds are inverse over the whole DateTimeOffset range, and the result is UTC.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Calendar;

[Verifiable]
public static class UnixTimeProved
{
    public static long RoundTrip(long seconds)
    {
        Spec.Requires(seconds >= -62135596800L && seconds <= 253402300799L, "The range FromUnixTimeSeconds accepts.");
        Spec.Ensures<long>(r => r == seconds, "The same count back.");
        var d = DateTimeOffset.FromUnixTimeSeconds(seconds);
        return d.Offset == TimeSpan.Zero ? d.ToUnixTimeSeconds() : 0;
    }

    public static bool SameInstant(long ms, int hours)
    {
        Spec.Requires(ms >= 0 && ms <= 253402200000000L && hours >= -14 && hours <= 14, "A time away from the end, and an offset.");
        Spec.Ensures<bool>(r => r, "Changing the offset keeps the instant; DateTime equality ignores the kind.");
        var d = DateTimeOffset.FromUnixTimeMilliseconds(ms);
        var moved = d.ToOffset(TimeSpan.FromHours(hours));
        return moved == d && moved.UtcDateTime == d.DateTime;
    }
}
