// #268: the controls for the non-null argument goal. A value that is not null, and a nullable value tested for null
// first, may be passed for a non-nullable parameter, stored in a non-nullable member, or added to a collection of a
// non-nullable element type; so may a Box<NpcSquare?> whose part was tested.
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public sealed record NpcSquare(int Size)
{
    public int Seven() => 7;
}

[Verifiable]
public sealed record NpcHolder(NpcSquare S);

[Verifiable]
public static class NpcApp
{
    public static int Seven(NpcSquare s)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return s.Seven();
    }

    public static int Size(ImmutableList<int> items)
    {
        Spec.Ensures<int>(r => r >= 0, "A count is never negative.");
        return items.Count;
    }

    public static int Fresh(int s)
    {
        Spec.Ensures<int>(r => r == 7, "A new square is not null.");
        return Seven(new NpcSquare(s));
    }

    public static int Tested(int s)
    {
        Spec.Ensures<int>(r => r == 7, "q is tested for null first.");
        NpcSquare? q = s > 0 ? new NpcSquare(s) : null;
        return q is null ? 7 : Seven(q);
    }

    public static int Held(int s)
    {
        Spec.Ensures<int>(r => r == 7, "q is tested for null first.");
        NpcSquare? q = s > 0 ? new NpcSquare(s) : null;
        return q is null ? 7 : new NpcHolder(q).S.Seven();
    }

    public static int Listed(int s)
    {
        Spec.Ensures<int>(r => r >= 0, "A count is never negative.");
        ImmutableList<int>? items = s > 0 ? ImmutableList<int>.Empty.Add(s) : null;
        return items is null ? 0 : Size(items);
    }

    public static int Added(int s)
    {
        Spec.Ensures<int>(r => r == 1, "One square was added.");
        NpcSquare? q = s > 0 ? new NpcSquare(s) : null;
        return q is null ? 1 : ImmutableList<NpcSquare>.Empty.Add(q).Count;
    }
}
