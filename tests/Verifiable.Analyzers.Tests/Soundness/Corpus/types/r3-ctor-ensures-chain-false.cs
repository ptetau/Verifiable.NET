// CtorPair(x) chains to CtorPair(x, 2) and promises X == Y, which is false unless x is 2.
// @expect: rejected
// @witness: Corpus.Types.CtorEnsuresChain.Make(1)
using System;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record CtorPair
{
    public int X { get; }
    public int Y { get; }

    public CtorPair(int x, int y)
    {
        Spec.Ensures(X == x && Y == y, "Both values are kept.");
        X = x;
        Y = y;
    }

    public CtorPair(int x) : this(x, 2)
    {
        Spec.Ensures(X == Y, "Both values are the same.");
    }
}

public static class CtorEnsuresChain
{
    public static int Make(int x)
    {
        var made = new CtorPair(x);
        if (made.X != made.Y) throw new InvalidOperationException("The constructor's postcondition X == Y is false.");
        return made.X;
    }
}
