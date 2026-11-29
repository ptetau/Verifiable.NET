// ImmutableArray.Equals compares the underlying array references, so two arrays built apart are different GroupBy keys.
// @expect: rejected
// @witness: Corpus.Types.R3GroupArr.SameGroup(1)
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class R3GroupArr
{
    public static bool SameGroup(int x)
    {
        Spec.Ensures<bool>(r => r, "Arrays with equal items share a group.");
        var xs = ImmutableList.Create(ImmutableArray.Create(x), ImmutableArray.Create(x));
        return xs.GroupBy(k => k).Any(g => g.Count() > 1);
    }
}
