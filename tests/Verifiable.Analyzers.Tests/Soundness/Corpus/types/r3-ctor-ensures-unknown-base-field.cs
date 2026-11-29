// CtorDerived promises X == y, but X is set by a base constructor that stores y + 1 and promises nothing.
// @expect: rejected
// @witness: Corpus.Types.CtorEnsuresUnknownBase.Make(1)
using System;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record CtorSilentBase
{
    public int X { get; }

    public CtorSilentBase(int x)
    {
        Spec.Requires(x > 0 && x < 1000, "A small positive value.");
        X = x + 1;
    }
}

[Verifiable]
public sealed record CtorDerived : CtorSilentBase
{
    public CtorDerived(int y) : base(y)
    {
        Spec.Requires(y > 0 && y < 1000, "A small positive value.");
        Spec.Ensures(X == y, "X is y.");
    }
}

public static class CtorEnsuresUnknownBase
{
    public static int Make(int y)
    {
        var made = new CtorDerived(y);
        if (made.X != y) throw new InvalidOperationException("The constructor's postcondition X == y is false.");
        return made.X;
    }
}
