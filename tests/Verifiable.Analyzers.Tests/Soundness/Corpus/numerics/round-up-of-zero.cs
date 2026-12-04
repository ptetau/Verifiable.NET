// RoundUpToPowerOf2(0) is 0, not 1.
// @expect: rejected
// @witness: Corpus.Numerics.RoundUpZero.Run(0UL)
using System.Numerics;
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class RoundUpZero
{
    public static ulong Run(ulong x)
    {
        Spec.Ensures<ulong>(r => r >= 1UL, "Wrong: 0 rounds to 0.");
        return BitOperations.RoundUpToPowerOf2(x);
    }
}
