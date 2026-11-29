// DateTime.Equals(object) is false for a boxed value of another type, even one with the same ticks.
// @expect: rejected
// @witness: Corpus.Types.ObjectEquals.Same(new System.DateTime(5), new System.DateTimeOffset(new System.DateTime(5), System.TimeSpan.Zero))
using System;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class ObjectEquals
{
    public static bool Same(DateTime a, DateTimeOffset b)
    {
        Spec.Requires(a.Ticks == b.UtcTicks, "Same ticks.");
        Spec.Ensures<bool>(r => r == true, "Wrong: a boxed DateTimeOffset is never equal to a DateTime.");
        return a.Equals((object)b);
    }
}
