// Spreading a null list throws.
// @expect: rejected
// @witness: Corpus.Collections.SpreadNullList.Copy(null)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SpreadNullList
{
    public static ImmutableList<int> Copy(ImmutableList<int>? xs) => [.. xs!];
}
