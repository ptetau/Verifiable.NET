// A correct program: new ValueTuple<A, B>(a, b) holds the values it was made with.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclCtorTuple
{
    public static int Tuple(int a, int b)
    {
        Spec.Requires(a >= -1000 && a <= 1000 && b >= -1000 && b <= 1000, "Small values.");
        Spec.Ensures<int>(r => r == a - b, "The difference of the parts.");
        var t = new ValueTuple<int, int>(a, b);
        return t.Item1 - t.Item2;
    }
}
