// BcExp's constructor requires x > 0 but passes x - 1 to a base constructor that requires a positive argument; x = 1 breaks it.
// @expect: rejected
// @witness: Corpus.Types.BaseCallExplicit.Make(1)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record BcExpBase
{
    public int X { get; }

    public BcExpBase(int x)
    {
        Spec.Requires(x > 0, "The base needs a positive value.");
        X = x;
    }
}

[Verifiable]
public sealed record BcExp : BcExpBase
{
    public BcExp(int x) : base(x - 1)
    {
        Spec.Requires(x > 0 && x < 1000, "A small positive value.");
    }
}

public static class BaseCallExplicit
{
    public static int Make(int x)
    {
        return new BcExp(x).X;
    }
}
