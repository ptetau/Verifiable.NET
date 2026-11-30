// A correct program: 2048 + 1 is a tie in binary16 (the spacing is 2 there), and rounds to even, so it is 2048; 2050 + 1 rounds up to 2052.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfTie
{
    public static Half AddOne(bool up)
    {
        Spec.Ensures<Half>(r => up ? r == (Half)2052f : r == (Half)2048f, "Ties go to even.");
        return (up ? (Half)2050f : (Half)2048f) + (Half)1f;
    }
}
