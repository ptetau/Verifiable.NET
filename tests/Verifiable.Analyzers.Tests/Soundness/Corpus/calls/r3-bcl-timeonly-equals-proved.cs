// A correct program: TimeOnly.Equals compares the time of day.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclTimeOnlyEqualsProved
{
    public static bool Same(TimeOnly a, TimeOnly b)
    {
        Spec.Ensures<bool>(r => r == (a == b), "Equal exactly when the times are.");
        return a.Equals(b);
    }
}
