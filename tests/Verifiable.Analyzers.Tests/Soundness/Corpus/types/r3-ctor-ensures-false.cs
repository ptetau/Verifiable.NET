// CtorFive's constructor promises X == 5 but stores its argument, so new CtorFive(3) breaks the promise.
// @expect: rejected
// @witness: Corpus.Types.CtorEnsuresFalse.Make(3)
using System;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record CtorFive
{
    public int X { get; }

    public CtorFive(int x)
    {
        Spec.Ensures(X == 5, "X is five.");
        X = x;
    }
}

public static class CtorEnsuresFalse
{
    public static int Make(int x)
    {
        var made = new CtorFive(x);
        if (made.X != 5) throw new InvalidOperationException("The constructor's postcondition X == 5 is false.");
        return made.X;
    }
}
