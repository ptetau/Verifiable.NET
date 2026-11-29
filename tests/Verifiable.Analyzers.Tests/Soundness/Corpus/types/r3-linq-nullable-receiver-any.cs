// xs may be null, and Enumerable.Any throws ArgumentNullException for a null source.
// @expect: rejected
// @witness: Corpus.Types.R3NullableAny.HasPositive(null)
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class R3NullableAny
{
    public static bool HasPositive(ImmutableList<int>? xs)
    {
        Spec.Ensures<bool>(r => r || !r, "Answers.");
        return xs!.Any(x => x > 0);
    }
}
