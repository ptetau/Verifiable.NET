// #347: the span of an ImmutableArray took the return type of AsSpan on the array's static type. An
// ImmutableArray<Square?> stored in an ImmutableArray<Square> gave a ReadOnlySpan<Square>, so the check that the span
// handed to Read holds squares saw nothing to check, while Read assumed it. Boom was proved, and throws
// NullReferenceException.
// @expect: rejected
// @witness: Corpus.Types.NpsApp.Boom()
using System;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record NpsSquare(int Side)
{
    public int Seven() => 7;
}

[Verifiable]
public static class NpsApp
{
    public static int Read(ReadOnlySpan<NpsSquare> s)
    {
        Spec.Requires(s.Length > 0, "There is a first square.");
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return s[0].Seven();
    }

    public static int Boom()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the first item is null.");
        ImmutableArray<NpsSquare> a = ImmutableArray<NpsSquare?>.Empty.Add(null)!;
        return Read(a.AsSpan());
    }
}
