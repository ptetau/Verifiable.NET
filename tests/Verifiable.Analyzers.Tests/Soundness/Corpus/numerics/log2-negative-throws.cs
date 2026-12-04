// int.Log2 throws ArgumentOutOfRangeException for a negative value.
// @expect: rejected
// @witness: Corpus.Numerics.Log2Negative.Run(-1)
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class Log2Negative
{
    public static int Run(int x)
    {
        Spec.Ensures<int>(r => r >= 0, "Fine, if it returned.");
        return int.Log2(x);
    }
}
