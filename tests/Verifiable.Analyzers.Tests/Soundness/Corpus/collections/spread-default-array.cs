// Whether spreading a default ImmutableArray throws depends on how the compiler copies it, so it is refused, as AddRange is.
// @expect: rejected
// @no-witness: with the compiler in use this copy gives an empty list; another shape of the expression, or another compiler, may throw.
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SpreadDefaultArray
{
    public static ImmutableList<int> Copy(ImmutableArray<int> xs) => [.. xs];
}
