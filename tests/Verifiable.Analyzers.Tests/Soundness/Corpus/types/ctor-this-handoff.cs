// #347 (review of #351): a constructor hands a copy of `this` to a method that reads S before S is stored. The method
// assumed S non-null from its parameter's type and the hand-off checked nothing, so Boom was proved, and throws
// NullReferenceException.
// @expect: rejected
// @witness: Corpus.Types.CthApp.Boom(1)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record CthSquare(int Side)
{
    public int Seven() => 7;
}

[Verifiable]
public sealed record CthHolder
{
    public CthSquare S { get; }

    public int N { get; }

    public CthHolder(int n)
    {
        Spec.Requires(n >= 1 && n <= 3, "Anything.");
        var me = this;
        var r = CthApp.Read(me);
        S = new CthSquare(r);
        N = r;
    }
}

[Verifiable]
public static class CthApp
{
    public static int Read(CthHolder h)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return h.S.Seven();
    }

    public static int Boom(int n)
    {
        Spec.Requires(n >= 1 && n <= 3, "Anything.");
        Spec.Ensures<int>(r => r >= 0, "Wrong: the constructor throws.");
        var h = new CthHolder(n);
        return 1;
    }
}
