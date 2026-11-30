// Only the integers up to 2048 are all Half values: (Half)2049 is 2048, so the round trip through Half loses it.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3HalfFromInt.RoundTrip(2049)
// @witness: Corpus.Arithmetic.R3HalfFromInt.RoundTrip(4097)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfFromInt
{
    public static int RoundTrip(int i)
    {
        Spec.Requires(i >= 0 && i <= 60000, "In range.");
        Spec.Ensures<int>(r => r == i, "Unchanged.");
        return (int)(Half)i;
    }
}
