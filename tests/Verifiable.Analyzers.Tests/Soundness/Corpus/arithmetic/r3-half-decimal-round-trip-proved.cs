// A correct program: a finite Half converts to decimal (through float, close to its value; the runtimes differ in the digits), and a decimal with few digits converts to Half exactly.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfDecimal
{
    public static decimal ToDecimal()
    {
        Spec.Ensures<decimal>(r => r >= 1.49m && r <= 1.51m, "Close to 1.5.");
        return (decimal)(Half)1.5f;
    }

    public static Half FromDecimal()
    {
        Spec.Ensures<Half>(r => r == (Half)1.5f, "Exact.");
        return (Half)1.5m;
    }

    public static Half Narrow(decimal m)
    {
        Spec.Requires(m >= 0m && m <= 1000m, "Small.");
        Spec.Ensures<Half>(r => r >= (Half)0f && r <= (Half)1000f, "In range, never NaN.");
        return (Half)m;
    }
}
