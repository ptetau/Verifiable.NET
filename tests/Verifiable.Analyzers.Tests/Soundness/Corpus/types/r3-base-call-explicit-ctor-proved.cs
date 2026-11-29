// BcExpOk's constructor requires x > 1, so the x - 1 it passes to the base constructor is positive.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record BcExpOkBase
{
    public int X { get; }

    public BcExpOkBase(int x)
    {
        Spec.Requires(x > 0, "The base needs a positive value.");
        X = x;
    }
}

[Verifiable]
public sealed record BcExpOk : BcExpOkBase
{
    public BcExpOk(int x) : base(x - 1)
    {
        Spec.Requires(x > 1 && x < 1000, "A small value above one.");
    }
}
