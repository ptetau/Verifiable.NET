// The primary constructor of BcRec passes 0 to its base record, whose constructor requires a positive argument.
// @expect: rejected
// @witness: Corpus.Types.BaseCallPrimaryRecord.Make()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record BcRecBase
{
    public int X { get; }

    public BcRecBase(int x)
    {
        Spec.Requires(x > 0, "The base needs a positive value.");
        X = x;
    }
}

[Verifiable]
public sealed record BcRec() : BcRecBase(0);

public static class BaseCallPrimaryRecord
{
    public static int Make()
    {
        return new BcRec().X;
    }
}
