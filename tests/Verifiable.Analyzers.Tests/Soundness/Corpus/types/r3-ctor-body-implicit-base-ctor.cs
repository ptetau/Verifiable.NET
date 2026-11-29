// R's constructor sets B and calls the base record's parameterless constructor implicitly, which sets X to 5.
// @expect: rejected
// @witness: Corpus.Types.CtorImplicitBase.Make(1)
using Verifiable.Contracts;

namespace Corpus.Types;

public record CibBase
{
    public int X { get; init; }

    public CibBase()
    {
        X = 5;
    }
}

public sealed record CibDerived : CibBase
{
    public int B { get; }

    public CibDerived(int b)
    {
        B = b;
    }
}

[Verifiable]
public static class CtorImplicitBase
{
    public static int Make(int b)
    {
        Spec.Ensures<int>(r => r == 0, "X is never set, so it is 0.");
        return new CibDerived(b).X;
    }
}
