// RotateLeft brings the top bit around to the bottom, a shift drops it.
// @expect: rejected
// @witness: Corpus.Numerics.RotateNotShift.Run(2147483648u, 1)
using System.Numerics;
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class RotateNotShift
{
    public static uint Run(uint x, int k)
    {
        Spec.Requires(k >= 0 && k < 32, "In range.");
        Spec.Ensures<uint>(r => r == x << k, "Wrong: the bits shifted out come back at the bottom.");
        return BitOperations.RotateLeft(x, k);
    }
}
