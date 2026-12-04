// RoundUpToPowerOf2 of a value above 2^31 wraps to 0, so the result is not always at least the argument.
// @expect: rejected
// @witness: Corpus.Numerics.RoundUpWraps.Run(2147483649u)
using System.Numerics;
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class RoundUpWraps
{
    public static uint Run(uint x)
    {
        Spec.Ensures<uint>(r => r >= x, "Wrong: 2^31 + 1 rounds up to 0.");
        return BitOperations.RoundUpToPowerOf2(x);
    }
}
