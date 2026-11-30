// A correct program: (double)x of an Int128 or UInt128 is x rounded to nearest; (float)x rounds that double again.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3Int128ToDoubleOk
{
    public static double Small(Int128 x)
    {
        Spec.Requires(x == -9007199254740993, "-(2^53 + 1)");
        Spec.Ensures<double>(r => r == -9007199254740992.0, "The tie rounds to even.");
        return (double)x;
    }

    public static double Top(UInt128 x)
    {
        Spec.Requires(x == UInt128.MaxValue, "The top.");
        Spec.Ensures<double>(r => r == 340282366920938463463374607431768211456.0, "Rounds up to 2^128.");
        return (double)x;
    }

    public static float Bottom(Int128 x)
    {
        Spec.Requires(x == Int128.MinValue, "The bottom.");
        Spec.Ensures<float>(r => r == -170141183460469231731687303715884105728f, "-2^127 is exact.");
        return (float)x;
    }
}
