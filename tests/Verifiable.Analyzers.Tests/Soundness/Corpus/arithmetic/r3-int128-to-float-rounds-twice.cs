// (float)x of an Int128 is (float)(double)x on every runtime: it rounds twice, so it can differ from (float)(long)x,
// which rounds once. 2^60 + 2^36 + 1 is a double tie that rounds to 2^60, where the float nearest it is 2^60 + 2^37.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3Int128ToFloat.AsFloat(1152921573326323713L)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3Int128ToFloat
{
    public static float AsFloat(long x)
    {
        Spec.Requires(x > 0, "Positive.");
        Spec.Ensures<float>(r => r == (float)x, "The same float as from a long.");
        return (float)(Int128)x;
    }
}
