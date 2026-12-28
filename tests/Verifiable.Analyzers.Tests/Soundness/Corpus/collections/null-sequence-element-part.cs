// #319: a list whose elements are not null, but whose elements' parts may be (an ImmutableList<NsePBox<NseSquare?>>, or an
// ImmutableList<ImmutableList<NseSquare?>>), was handed on as one whose elements' parts are not null. The check stopped at
// the elements themselves, so BoxedBoom and ListedBoom were proved: each throws NullReferenceException.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Collections.NseApp.BoxedBoom()
// @witness: Corpus.Collections.NseApp.ListedBoom()
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public sealed record NseSquare(int Side)
{
    public int Seven() => 7;
}

[Verifiable]
public sealed record NseBox<T>(T Value);

[Verifiable]
public static class NseApp
{
    public static int ReadBoxed(ImmutableList<NseBox<NseSquare>> xs)
    {
        Spec.Requires(xs.Count > 0, "Not empty.");
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return xs[0].Value.Seven();
    }

    public static int ReadListed(ImmutableList<ImmutableList<NseSquare>> xs)
    {
        Spec.Requires(xs.Count > 0 && xs[0].Count > 0, "Not empty.");
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return xs[0][0].Seven();
    }

    public static int BoxedBoom()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the box holds null.");
        var xs = ImmutableList.Create(new NseBox<NseSquare?>(null));
        return ReadBoxed((ImmutableList<NseBox<NseSquare>>)(object)xs);
    }

    public static int ListedBoom()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the inner list holds null.");
        var xs = ImmutableList.Create(ImmutableList<NseSquare?>.Empty.Add(null));
        return ReadListed(xs!);
    }
}
