// -0.0 equals 0.0 under double.Equals, which the default comparer uses: IndexOf finds it.
// @expect: rejected
// @witness: Corpus.Collections.SeqDoubleNegativeZeroIsFound.Find(0)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SeqDoubleNegativeZeroIsFound
{
    public static int Find(int x)
    {
        Spec.Ensures<int>(r => r == -1, "Wrong: -0.0 is not 0.0.");
        return ImmutableArray.Create(0.0 + x).IndexOf(-0.0);
    }
}
