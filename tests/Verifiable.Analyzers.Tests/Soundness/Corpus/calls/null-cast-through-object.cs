// #268: a cast through object changes what the parts of a value may be, and the runtime does not check them: an
// ImmutableList<NctSquare?> holding a null became an ImmutableList<NctSquare>, and a NctBox<NctSquare?> holding a null a
// NctBox<NctSquare>. First and BoxSeven were proved as if their parts are not null: both calls throw
// NullReferenceException.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Calls.NctApp.CastList()
// @witness: Corpus.Calls.NctApp.CastBox()
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public sealed record NctSquare(int Size)
{
    public int Seven() => 7;
}

[Verifiable]
public sealed record NctBox<T>(T Value);

[Verifiable]
public static class NctApp
{
    public static int First(ImmutableList<NctSquare> xs)
    {
        Spec.Requires(xs.Count > 0, "Not empty.");
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return xs[0].Seven();
    }

    public static int BoxSeven(NctBox<NctSquare> b)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return b.Value.Seven();
    }

    public static int CastList()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the element is null.");
        ImmutableList<NctSquare?> m = [null];
        return First((ImmutableList<NctSquare>)(object)m);
    }

    public static int CastBox()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the boxed square is null.");
        var b = new NctBox<NctSquare?>(null);
        return BoxSeven((NctBox<NctSquare>)(object)b);
    }
}
