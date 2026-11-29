// Two stamps with the same instant share a GroupBy group whatever their offsets, as DateTimeOffset.Equals says.
// @expect: proved
using System;
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class R3GroupDtoOk
{
    public static bool Shared(DateTimeOffset a, DateTimeOffset b)
    {
        Spec.Requires(a == b, "The same instant.");
        Spec.Ensures<bool>(r => r, "They share a group.");
        var xs = ImmutableList.Create(a, b);
        return xs.GroupBy(x => x).Any(g => g.Count() > 1);
    }
}
