// (x / 3) * 3 is not always x in binary16: the quotient is rounded.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3HalfDivision.Back((System.Half)1.5009765625)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfDivision
{
    public static Half Back(Half x)
    {
        Spec.Requires(x >= (Half)1f && x <= (Half)100f, "In range.");
        Spec.Ensures<Half>(r => r == x, "Division undone.");
        return x / (Half)3f * (Half)3f;
    }
}
