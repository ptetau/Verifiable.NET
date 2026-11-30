// A Half can be NaN (0 / 0), and NaN == NaN is false.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3HalfNan.Same((System.Half)0f / (System.Half)0f)
// @witness: Corpus.Arithmetic.R3HalfNan.Same((System.Half)float.NaN)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfNan
{
    public static bool Same(Half x)
    {
        Spec.Ensures<bool>(r => r, "Every value equals itself.");
        return x == x;
    }
}
