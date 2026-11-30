// In binary16 the spacing is 2 from 2048 up, so x + 1 is x again (a tie, to even): adding 1 does not always make a Half bigger.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3HalfAddOne.Next((System.Half)2048f)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfAddOne
{
    public static Half Next(Half x)
    {
        Spec.Requires(x >= (Half)0f && x <= (Half)60000f, "In range.");
        Spec.Ensures<Half>(r => r > x, "Bigger.");
        return x + (Half)1f;
    }
}
