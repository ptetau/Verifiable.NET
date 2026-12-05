// A correct program: items are compared with double.Equals, so NaN is found, and -0.0 finds 0.0.
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SeqDoubleEqualityProved
{
    public static bool HasNaN()
    {
        Spec.Ensures<bool>(r => r, "NaN equals NaN.");
        return ImmutableArray.Create(0.0, double.NaN).Contains(double.NaN);
    }

    public static int NegativeZero()
    {
        Spec.Ensures<int>(r => r == 1, "-0.0 equals 0.0.");
        return ImmutableList.Create(1.0, 0.0).IndexOf(-0.0);
    }
}
