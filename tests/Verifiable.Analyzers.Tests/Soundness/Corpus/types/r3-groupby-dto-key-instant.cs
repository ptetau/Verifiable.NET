// GroupBy uses DateTimeOffset.Equals, which compares the instant, so two stamps with different offsets share a group.
// @expect: rejected
// @witness: Corpus.Types.R3GroupDto.AllUnique(new System.DateTimeOffset(2020, 1, 1, 0, 0, 0, System.TimeSpan.Zero), new System.DateTimeOffset(2020, 1, 1, 1, 0, 0, System.TimeSpan.FromHours(1)))
using System;
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class R3GroupDto
{
    public static bool AllUnique(DateTimeOffset a, DateTimeOffset b)
    {
        Spec.Requires(a == b && a.Offset != b.Offset, "The same instant seen from two offsets.");
        Spec.Ensures<bool>(r => r, "Different offsets are different keys.");
        var xs = ImmutableList.Create(a, b);
        return xs.GroupBy(x => x).All(g => g.Count() == 1);
    }
}
