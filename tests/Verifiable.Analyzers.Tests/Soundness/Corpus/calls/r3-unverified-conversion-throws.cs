// An explicit conversion in a type that is not [Verifiable] is unverified code, here one that throws. A [Verifiable]
// method must not call it as if it were verified (VER006). (Before #146 every user-defined conversion was trusted as pure,
// so a caller whose contract did not mention the value built clean.)
// @expect: rejected
// @witness: Corpus.Calls.R3UnverifiedConversionThrows.Amount(5)
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

public readonly record struct Cents3b(int V)
{
    public static explicit operator int(Cents3b c) => c.V > 0 ? throw new InvalidOperationException("No conversion.") : 0;
}

[Verifiable]
public static class R3UnverifiedConversionThrows
{
    public static int Amount(int v)
    {
        Spec.Requires(v >= 0 && v <= 1000, "A small amount.");
        return (int)new Cents3b(v);
    }
}
