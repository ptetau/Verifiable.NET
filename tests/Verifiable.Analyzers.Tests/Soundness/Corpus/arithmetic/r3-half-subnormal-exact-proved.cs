// A correct program: the subnormals are exact multiples of 2^-24, so doubling the smallest one is exact, and 1023 of them plus one more is the smallest normal.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfSubnormalExact
{
    public static Half Twice()
    {
        Spec.Ensures<Half>(r => r == (Half)1.1920928955078125E-07, "2 * 2^-24.");
        return (Half)5.9604644775390625E-08 * (Half)2f;
    }

    public static Half SmallestNormal()
    {
        Spec.Ensures<Half>(r => r == (Half)6.103515625E-05, "2^-14.");
        return (Half)6.097555160522461E-05 + (Half)5.9604644775390625E-08;
    }
}
