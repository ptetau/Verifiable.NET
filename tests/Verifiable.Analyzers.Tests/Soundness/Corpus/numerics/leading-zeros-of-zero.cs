// LeadingZeroCount(0) is 32, not 31 (the highest set bit does not exist).
// @expect: rejected
// @witness: Corpus.Numerics.LeadingZerosOfZero.Run(0u)
using System.Numerics;
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class LeadingZerosOfZero
{
    public static int Run(uint x)
    {
        Spec.Ensures<int>(r => r <= 31, "Wrong: LeadingZeroCount(0) is 32.");
        return BitOperations.LeadingZeroCount(x);
    }
}
