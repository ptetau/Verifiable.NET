// #320: within the depth the check goes to, a value three collections deep whose innermost item breaks its type's rule
// is refuted where it is made (MakeBad), not refused: ReadBad(MakeBad()) returns -1.
// @expect: rejected
// @witness: Corpus.Collections.TdkApp.ReadBad(Corpus.Collections.TdkApp.MakeBad())
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public sealed record TdkPos(int X)
{
    [Invariant("X must be positive.")]
    public bool IsPositive => X > 0;
}

[Verifiable]
public static class TdkApp
{
    public static ImmutableList<ImmutableList<ImmutableList<TdkPos>>> MakeBad()
    {
        var l1 = ImmutableList.Create(new TdkPos(-1));
        var l2 = ImmutableList.Create(l1);
        return ImmutableList.Create(l2);
    }

    public static int ReadBad(ImmutableList<ImmutableList<ImmutableList<TdkPos>>> l3)
    {
        Spec.Requires(l3.Count > 0 && l3[0].Count > 0 && l3[0][0].Count > 0, "Not empty, all the way in.");
        Spec.Ensures<int>(r => r > 0, "Relies on the invariant MakeBad breaks.");
        return l3[0][0][0].X;
    }
}
