// #320: the check that a value handed on keeps its type's rules stopped, without a word, at the fourth collection inside
// it. MakeBad returns an IfdPos(-1) four lists deep and was proved; ReadBad assumes each element it reads keeps the
// [Invariant] of IfdPos, and was proved to return a positive number. ReadBad(MakeBad()) returns -1.
// @expect: rejected
// @witness: Corpus.Collections.IfdApp.ReadBad(Corpus.Collections.IfdApp.MakeBad())
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public sealed record IfdPos(int X)
{
    [Invariant("X must be positive.")]
    public bool IsPositive => X > 0;
}

[Verifiable]
public static class IfdApp
{
    public static ImmutableList<ImmutableList<ImmutableList<ImmutableList<IfdPos>>>> MakeBad()
    {
        var l1 = ImmutableList.Create(new IfdPos(-1));
        var l2 = ImmutableList.Create(l1);
        var l3 = ImmutableList.Create(l2);
        return ImmutableList.Create(l3);
    }

    public static int ReadBad(ImmutableList<ImmutableList<ImmutableList<ImmutableList<IfdPos>>>> l4)
    {
        Spec.Requires(l4.Count > 0 && l4[0].Count > 0 && l4[0][0].Count > 0 && l4[0][0][0].Count > 0, "Not empty, all the way in.");
        Spec.Ensures<int>(r => r > 0, "Wrong: proved positive from an invariant nobody checked.");
        return l4[0][0][0][0].X;
    }
}
