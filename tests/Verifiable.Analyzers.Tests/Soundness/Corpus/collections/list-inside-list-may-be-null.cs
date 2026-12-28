// A list inside a list that its type says may be null: reading it in a quantifier may throw.
// @expect: rejected
// @witness: Corpus.Collections.InnerListMayBeNull.Run()
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class InnerListMayBeNull
{
    public static bool AnySeven(ImmutableList<ImmutableList<int>?> rows) => rows.Any(row => row!.Any(x => x == 7));

    public static bool Run() => AnySeven([null]);
}
