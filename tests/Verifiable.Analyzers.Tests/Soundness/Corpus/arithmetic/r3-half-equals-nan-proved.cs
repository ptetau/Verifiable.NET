// A correct program: Half.Equals says NaN equals NaN (unlike ==), so x.Equals(x) always holds; and -0 equals +0 both ways.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfEquals
{
    public static bool Self(Half x)
    {
        Spec.Ensures<bool>(r => r, "Equals is reflexive.");
        return x.Equals(x);
    }

    public static bool Zeros()
    {
        Spec.Ensures<bool>(r => r, "-0 and +0 are equal.");
        var negativeZero = (Half)(-0.0);
        return negativeZero == (Half)0f && negativeZero.Equals((Half)0f) && negativeZero.CompareTo((Half)0f) == 0;
    }
}
