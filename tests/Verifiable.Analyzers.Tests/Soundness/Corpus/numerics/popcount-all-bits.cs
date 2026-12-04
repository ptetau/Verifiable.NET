// uint.MaxValue has all 32 bits set, so a population count of 31 at most is wrong.
// @expect: rejected
// @witness: Corpus.Numerics.PopCountAllBits.Run(uint.MaxValue)
using System.Numerics;
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class PopCountAllBits
{
    public static int Run(uint x)
    {
        Spec.Ensures<int>(r => r <= 31, "Wrong: all 32 bits can be set.");
        return BitOperations.PopCount(x);
    }
}
