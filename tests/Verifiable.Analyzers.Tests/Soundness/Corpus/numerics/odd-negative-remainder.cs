// A negative odd number has remainder -1, not 1, so comparing the remainder with 1 misses it.
// @expect: rejected
// @witness: Corpus.Numerics.OddNegative.Run(-3)
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class OddNegative
{
    public static bool Run(int x)
    {
        Spec.Ensures<bool>(r => r == (x % 2 == 1), "Wrong: the remainder of -3 is -1.");
        return int.IsOddInteger(x);
    }
}
