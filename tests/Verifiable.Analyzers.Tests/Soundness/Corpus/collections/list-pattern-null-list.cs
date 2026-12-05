// A null ImmutableList matches no list pattern, not even [..]: the switch below throws SwitchExpressionException for it.
// @expect: rejected
// @witness: Corpus.Collections.ListPatternNullList.Kind(-1)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class ListPatternNullList
{
    public static int Kind(int n)
    {
        ImmutableList<int>? xs = n < 0 ? null : ImmutableList.Create(n);
#pragma warning disable CS8655
        return xs switch { [] => 0, [..] => 1 };
#pragma warning restore CS8655
    }
}
