// int.MinValue has one bit set, but is not a power of two: IsPow2 is false for it.
// @expect: rejected
// @witness: Corpus.Numerics.IsPow2MinValue.Run(int.MinValue)
using System.Numerics;
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class IsPow2MinValue
{
    public static bool Run(int x)
    {
        Spec.Ensures<bool>(r => r == ((x & (x - 1)) == 0 && x != 0), "Wrong: the sign bit makes int.MinValue negative.");
        return BitOperations.IsPow2(x);
    }
}
