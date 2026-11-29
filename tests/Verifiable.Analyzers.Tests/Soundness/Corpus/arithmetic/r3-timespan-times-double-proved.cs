// A TimeSpan scaled by a finite factor that keeps it in range: no overflow, and its ticks are the product rounded to even
// (3.5 rounds to 4, 2.5 to 2). The run on the real runtime checks the numbers.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3TimeSpanScaleOk
{
    public static long Doubled()
    {
        Spec.Ensures<long>(r => r == 6L, "3 ticks doubled.");
        return (new TimeSpan(3L) * 2.0).Ticks;
    }

    public static long HalfOfSeven()
    {
        Spec.Ensures<long>(r => r == 4L, "3.5 rounds to even, 4.");
        return (new TimeSpan(7L) / 2.0).Ticks;
    }

    public static long HalfOfFive()
    {
        Spec.Ensures<long>(r => r == 2L, "2.5 rounds to even, 2.");
        return (0.5 * new TimeSpan(5L)).Ticks;
    }
}
