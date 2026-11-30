// A correct program: every integer of size at most 2048 is a Half, so an sbyte or a byte goes through Half unchanged.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfFromIntExact
{
    public static int RoundTrip(sbyte s)
    {
        Spec.Ensures<int>(r => r == s, "Unchanged.");
        return (int)(Half)s;
    }

    public static int FromByte(byte b)
    {
        Spec.Ensures<int>(r => r == b, "Unchanged.");
        Half h = b;
        return checked((int)h);
    }
}
