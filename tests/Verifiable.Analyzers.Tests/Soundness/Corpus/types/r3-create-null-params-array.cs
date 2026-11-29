// ImmutableList.Create(params int[]) throws ArgumentNullException for a null array, so no count comes back.
// @expect: rejected
// @witness: Corpus.Types.R3CreateNull.FromNull()
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class R3CreateNull
{
    public static int FromNull()
    {
        Spec.Ensures<int>(r => r >= 0, "A count is never negative.");
        var xs = ImmutableList.Create<int>((int[]?)null!);
        return xs.Count;
    }
}
