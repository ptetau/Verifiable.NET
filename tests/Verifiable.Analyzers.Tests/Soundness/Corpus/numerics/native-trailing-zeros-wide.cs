// nuint.TrailingZeroCount is not below 32: in a 64-bit process the value 2^40 has 40 trailing zeros.
// @expect: rejected
// @witness: Corpus.Numerics.NativeTrailingZeros.Run((nuint)1099511627776)
using System.Numerics;
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class NativeTrailingZeros
{
    public static int Run(nuint x)
    {
        Spec.Ensures<int>(r => r <= 32, "Wrong: a 64-bit nuint can have up to 63.");
        return BitOperations.TrailingZeroCount(x);
    }
}
