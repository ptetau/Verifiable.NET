// Correct: Equals(object) on a boxed DateTime is the typed comparison (ticks only, not Kind); another type or null is never equal.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class ObjectEqualsOk
{
    public static bool SameTicks(DateTime a, DateTime b)
    {
        Spec.Ensures<bool>(r => r == (a.Ticks == b.Ticks), "Boxed DateTime equality compares ticks.");
        return a.Equals((object)b);
    }

    public static bool NeverEqualToAnInt(DateTime a)
    {
        Spec.Ensures<bool>(r => r == false, "A boxed int is not a DateTime.");
        return a.Equals((object)5);
    }

    public static bool NeverEqualToNull(DateTime a)
    {
        Spec.Ensures<bool>(r => r == false, "Null is not a DateTime.");
        return a.Equals(null);
    }

    public static int CompareToNull(DateTime a)
    {
        Spec.Ensures<int>(r => r == 1, "Everything sorts after null.");
        return a.CompareTo(null);
    }

    public static int CompareBoxed(DateTime a, DateTime b)
    {
        Spec.Ensures<int>(r => r == (a < b ? -1 : a > b ? 1 : 0), "Same as the typed CompareTo.");
        return a.CompareTo((object)b);
    }
}
