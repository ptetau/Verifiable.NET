// CtorAbs promises X > 1 for a positive x, but x = 1 stores 1.
// @expect: rejected
// @witness: Corpus.Types.CtorEnsuresWhenFalse.Make(1)
using System;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record CtorAbs
{
    public int X { get; }

    public CtorAbs(int x)
    {
        Spec.Requires(x > -1000 && x < 1000, "A small value.");
        Spec.EnsuresWhen(x > 0, X > 1, "A positive value comes out above one.");
        if (x > 0) X = x; else X = -x;
    }
}

public static class CtorEnsuresWhenFalse
{
    public static int Make(int x)
    {
        var made = new CtorAbs(x);
        if (x > 0 && made.X <= 1) throw new InvalidOperationException("The constructor's postcondition X > 1 is false.");
        return made.X;
    }
}
