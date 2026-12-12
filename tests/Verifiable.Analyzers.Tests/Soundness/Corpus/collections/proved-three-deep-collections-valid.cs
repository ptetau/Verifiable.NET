// #320: a value three collections deep is checked all the way in: one whose innermost items keep their type's rules is
// proved where it is made and where it is passed, and a reader may rely on those rules.
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public sealed record TdcPos(int X)
{
    [Invariant("X must be positive.")]
    public bool IsPositive => X > 0;
}

[Verifiable]
public static class TdcApp
{
    public static ImmutableList<ImmutableList<ImmutableList<TdcPos>>> Make(int n)
    {
        Spec.Requires(n > 0, "Positive.");
        var l1 = ImmutableList.Create(new TdcPos(n));
        var l2 = ImmutableList.Create(l1);
        return ImmutableList.Create(l2);
    }

    public static int Read(ImmutableList<ImmutableList<ImmutableList<TdcPos>>> l3)
    {
        Spec.Requires(l3.Count > 0 && l3[0].Count > 0 && l3[0][0].Count > 0, "Not empty, all the way in.");
        Spec.Ensures<int>(r => r > 0, "Every position is positive.");
        return l3[0][0][0].X;
    }

    public static int RoundTrip(int n)
    {
        Spec.Requires(n > 0, "Positive.");
        Spec.Ensures<int>(r => r > 0, "Every position is positive.");
        var l3 = ImmutableList.Create(ImmutableList.Create(ImmutableList.Create(new TdcPos(n))));
        return Read(l3);
    }
}
