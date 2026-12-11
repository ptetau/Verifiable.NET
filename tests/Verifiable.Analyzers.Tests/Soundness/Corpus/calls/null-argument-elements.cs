// #268: the elements of a collection, and the elements of a tuple, whose type is not nullable are assumed not null
// where they are read. A collection expression, ImmutableList.Add and a tuple each put null there, and First and
// TupleSeven were proved to read it: each throws NullReferenceException.
// @expect: rejected
// @witness: Corpus.Calls.NaeApp.Expression(0)
// @witness: Corpus.Calls.NaeApp.Added(0)
// @witness: Corpus.Calls.NaeApp.Tuple(0)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public sealed record NaeSquare(int Size)
{
    public int Seven() => 7;
}

[Verifiable]
public static class NaeApp
{
    public static int First(ImmutableList<NaeSquare> items)
    {
        Spec.Requires(items.Count > 0, "Not empty.");
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return items[0].Seven();
    }

    public static int TupleSeven((NaeSquare Square, int N) t)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return t.Square.Seven();
    }

    public static int Expression(int s)
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: q is null for s <= 0.");
        NaeSquare? q = s > 0 ? new NaeSquare(s) : null;
        ImmutableList<NaeSquare> items = [q!];
        return First(items);
    }

    public static int Added(int s)
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: q is null for s <= 0.");
        NaeSquare? q = s > 0 ? new NaeSquare(s) : null;
        return First(ImmutableList<NaeSquare>.Empty.Add(q!));
    }

    public static int Tuple(int s)
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: q is null for s <= 0.");
        NaeSquare? q = s > 0 ? new NaeSquare(s) : null;
        return TupleSeven((q!, s));
    }
}
