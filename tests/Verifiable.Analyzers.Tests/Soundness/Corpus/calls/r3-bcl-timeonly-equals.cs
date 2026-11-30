// TimeOnly.Equals compares the time of day: 00:01 and 00:02 are different times, so Equals is not always true.
// @expect: rejected
// @witness: Corpus.Calls.BclTimeOnlyEquals.Run(new System.TimeOnly(0, 1), new System.TimeOnly(0, 2))
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclTimeOnlyEquals
{
    public static bool Run(TimeOnly a, TimeOnly b)
    {
        Spec.Ensures<bool>(r => r, "Claims any two times are equal.");
        return a.Equals(b);
    }
}
