// A correct program: a Half widens to float and double exactly, so converting back gives the same value (NaN stays NaN).
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfWiden
{
    public static bool RoundTrip(Half h)
    {
        Spec.Ensures<bool>(r => r, "Exact.");
        return h != h || ((Half)(float)h == h && (Half)(double)h == h && (double)h == (double)(float)h);
    }
}
