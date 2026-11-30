// The smallest positive Half is 2^-24 (a subnormal); half of it is a tie between 0 and 2^-24 and rounds to even, 0.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3HalfSubnormal.Halve((System.Half)5.9604644775390625E-08)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfSubnormal
{
    public static Half Halve(Half x)
    {
        Spec.Requires(x > (Half)0f, "Positive.");
        Spec.Ensures<Half>(r => r > (Half)0f, "Still positive.");
        return x / (Half)2f;
    }
}
