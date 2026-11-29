// CtorEarly promises X == 4, but a positive n returns before X is set to 4.
// @expect: rejected
// @witness: Corpus.Types.CtorEnsuresEarly.Make(1)
using System;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record CtorEarly
{
    public int X { get; }

    public CtorEarly(int n)
    {
        Spec.Ensures(X == 4, "X ends as four.");
        X = 3;
        if (n > 0) return;
        X = 4;
    }
}

public static class CtorEnsuresEarly
{
    public static int Make(int n)
    {
        var made = new CtorEarly(n);
        if (made.X != 4) throw new InvalidOperationException("The constructor's postcondition X == 4 is false.");
        return made.X;
    }
}
