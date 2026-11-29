// xs may be null, and Enumerable.Count throws ArgumentNullException for a null source.
// @expect: rejected
// @witness: Corpus.Types.R3NullableLinq.CountOf(null)
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class R3NullableLinq
{
    public static int CountOf(ImmutableList<int>? xs)
    {
        Spec.Ensures<int>(r => r >= 0, "A count is never negative.");
        return xs.Count();
    }
}
