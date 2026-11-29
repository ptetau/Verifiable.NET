// DateOnly.Deconstruct gives the year, month and day; the locals it assigns are not left at zero.
// @expect: rejected
// @witness: Corpus.Types.DeconstructDateOnly.Year()
using System;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class DeconstructDateOnly
{
    public static int Year()
    {
        Spec.Ensures<int>(r => r == 0, "Claims the year is zero.");
        var (y, m, d) = new DateOnly(2000, 1, 2);
        return y;
    }
}
