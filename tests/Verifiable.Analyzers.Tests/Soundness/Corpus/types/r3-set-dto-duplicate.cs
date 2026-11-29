// An ImmutableHashSet compares DateTimeOffset items by instant, so adding the same instant at another offset adds nothing.
// @expect: rejected
// @witness: Corpus.Types.R3SetDto.TwoItems(new System.DateTimeOffset(2020, 1, 1, 0, 0, 0, System.TimeSpan.Zero), new System.DateTimeOffset(2020, 1, 1, 1, 0, 0, System.TimeSpan.FromHours(1)))
using System;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class R3SetDto
{
    public static int TwoItems(DateTimeOffset a, DateTimeOffset b)
    {
        Spec.Requires(a == b && a.Offset != b.Offset, "The same instant seen from two offsets.");
        Spec.Ensures<int>(r => r == 2, "Different offsets are different items.");
        var s = ImmutableHashSet<DateTimeOffset>.Empty.Add(a).Add(b);
        return s.Count;
    }
}
