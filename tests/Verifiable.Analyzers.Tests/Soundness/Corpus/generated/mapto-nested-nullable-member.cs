// #321: an ImmutableList<Square?> converts implicitly to an ImmutableList<Square>, so [MapTo] put lists holding nulls into
// a [Verifiable] target whose elements may not be null. The generator refuses the mapping now (VER203).
// @expect: rejected
// @no-witness: the generator writes no projection for the refused mapping, so nothing here can run it.
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Generated;

[Verifiable]
public sealed record NestedSquare(int Side);

[MapTo(typeof(NestedTarget))]
public sealed class NestedDto
{
    public ImmutableList<NestedSquare?> Items { get; set; } = ImmutableList<NestedSquare?>.Empty;
}

[Verifiable]
public sealed record NestedTarget(ImmutableList<NestedSquare> Items);

[Verifiable]
public static class NestedReader
{
    public static int Count(NestedTarget t)
    {
        Spec.Ensures<int>(r => r >= 0, "a count");
        return t.Items.Count;
    }
}
