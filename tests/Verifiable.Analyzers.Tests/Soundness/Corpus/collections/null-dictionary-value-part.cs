// #319: an ImmutableDictionary<int, NdvSquare?> holding a null was handed on as an ImmutableDictionary<int, NdvSquare>
// (C# only warns, and `!` silences it). Read is proved as if each value is not null, and no goal was set for the
// values of a dictionary, so Boom was proved: it throws NullReferenceException.
// @expect: rejected
// @witness: Corpus.Collections.NdvApp.Boom()
using System.Collections.Generic;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public sealed record NdvSquare(int Side)
{
    public int Seven() => 7;
}

[Verifiable]
public static class NdvApp
{
    public static int Read(ImmutableDictionary<int, NdvSquare> d)
    {
        Spec.Requires(d.KeyComparer == EqualityComparer<int>.Default && d.ContainsKey(1), "Key 1 is there.");
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return d[1].Seven();
    }

    public static int Boom()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the value at 1 is null.");
        var d = ImmutableDictionary<int, NdvSquare?>.Empty.Add(1, null);
        return Read(d!);
    }
}
