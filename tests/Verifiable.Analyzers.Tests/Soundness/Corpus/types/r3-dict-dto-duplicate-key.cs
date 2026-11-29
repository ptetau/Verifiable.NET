// An ImmutableDictionary compares DateTimeOffset keys by instant, so the second SetItem replaces the first.
// @expect: rejected
// @witness: Corpus.Types.R3DictDto.TwoKeys(new System.DateTimeOffset(2020, 1, 1, 0, 0, 0, System.TimeSpan.Zero), new System.DateTimeOffset(2020, 1, 1, 1, 0, 0, System.TimeSpan.FromHours(1)))
using System;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class R3DictDto
{
    public static int TwoKeys(DateTimeOffset a, DateTimeOffset b)
    {
        Spec.Requires(a == b && a.Offset != b.Offset, "The same instant seen from two offsets.");
        Spec.Ensures<int>(r => r == 2, "Different offsets are different keys.");
        var d = ImmutableDictionary<DateTimeOffset, int>.Empty.SetItem(a, 1).SetItem(b, 2);
        return d.Count;
    }
}
