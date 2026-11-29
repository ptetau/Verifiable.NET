// A TimeSpan scaled by a small finite factor stays in range, and its ticks are the rounded product.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3TimeSpanScaleOk
{
    public static long Scaled(long ticks)
    {
        Spec.Requires(ticks >= -1000L && ticks <= 1000L, "Small tick counts.");
        Spec.Ensures<long>(r => r >= -2000L && r <= 2000L, "Doubling stays in range.");
        return (new TimeSpan(ticks) * 2.0).Ticks;
    }

    public static long Half(long ticks)
    {
        Spec.Requires(ticks >= -1000L && ticks <= 1000L, "Small tick counts.");
        Spec.Ensures<long>(r => r >= -500L && r <= 500L, "Halving stays in range.");
        return (new TimeSpan(ticks) / 2.0).Ticks;
    }
}
