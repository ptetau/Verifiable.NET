// #267: Clear returns an empty dictionary as it is. One a builder emptied uses the default comparers but is not Empty.
// @expect: rejected
// @witness: Corpus.Collections.ComparerClearDict.Same(Corpus.Collections.ComparerClearDictMake.Emptied())
using System.Collections.Generic;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public sealed record ComparerClearDictHolder(ImmutableDictionary<int, int> Map);

[Unverifiable]
public static class ComparerClearDictMake
{
    public static ImmutableDictionary<int, int> Emptied()
    {
        var b = ImmutableDictionary.CreateBuilder<int, int>();
        b.Add(1, 1);
        b.Remove(1);
        return b.ToImmutable();
    }
}

[Verifiable]
public static class ComparerClearDict
{
    public static bool Same(ImmutableDictionary<int, int> d)
    {
        Spec.Requires(d.KeyComparer == EqualityComparer<int>.Default && d.ValueComparer == EqualityComparer<int>.Default, "The default comparers.");
        Spec.Ensures<bool>(r => r, "Wrong: an empty dictionary need not be Empty.");
        return new ComparerClearDictHolder(d.Clear()) == new ComparerClearDictHolder(ImmutableDictionary<int, int>.Empty);
    }
}
