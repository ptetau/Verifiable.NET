// BcRead's invariant says X is positive, but its constructor passes x = 0 to the base, then divides by the X it set.
// @expect: rejected
// @witness: Corpus.Types.BaseCallRead.Make(0)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record BcReadBase
{
    public int X { get; }

    public BcReadBase(int x)
    {
        X = x;
    }
}

[Verifiable]
public sealed record BcRead : BcReadBase
{
    public int Y { get; }

    public BcRead(int x) : base(x)
    {
        Y = 10 / X;
    }

    [Invariant("X is positive.")]
    public bool Positive() => X > 0;
}

public static class BaseCallRead
{
    public static int Make(int x)
    {
        return new BcRead(x).Y;
    }
}
