// The primary constructor of BcPar passes its own parameter, unchecked, to a base constructor that requires it positive.
// @expect: rejected
// @witness: Corpus.Types.BaseCallPrimaryParam.Make(0)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record BcParBase
{
    public int X { get; }

    public BcParBase(int x)
    {
        Spec.Requires(x > 0, "The base needs a positive value.");
        X = x;
    }
}

[Verifiable]
public sealed record BcPar(int N) : BcParBase(N);

public static class BaseCallPrimaryParam
{
    public static int Make(int n)
    {
        return new BcPar(n).X;
    }
}
