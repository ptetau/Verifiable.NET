// Log2(1) is 0, not 1.
// @expect: rejected
// @witness: Corpus.Numerics.Log2OfOne.Run(1u)
using System.Numerics;
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class Log2OfOne
{
    public static int Run(uint x)
    {
        Spec.Requires(x > 0u, "Positive.");
        Spec.Ensures<int>(r => r >= 1, "Wrong: Log2(1) is 0.");
        return BitOperations.Log2(x);
    }
}
