// #347 (review of #351): a constructor calls one of the object's own methods before it stores S, and the method reads S.
// The call's body was proved with S assumed non-null from its type, so Boom was proved, and throws
// NullReferenceException.
// @expect: rejected
// @witness: Corpus.Types.CtiApp.Boom(1)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record CtiSquare(int Side)
{
    public int Seven() => 7;
}

[Verifiable]
public sealed record CtiHolder
{
    public CtiSquare S { get; }

    public int N { get; }

    public CtiHolder(int n)
    {
        Spec.Requires(n >= 1 && n <= 3, "Anything.");
        var r = Get();
        S = new CtiSquare(r);
        N = r;
    }

    public int Get()
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return S.Seven();
    }
}

[Verifiable]
public static class CtiApp
{
    public static int Boom(int n)
    {
        Spec.Requires(n >= 1 && n <= 3, "Anything.");
        Spec.Ensures<int>(r => r >= 0, "Wrong: the constructor throws.");
        var h = new CtiHolder(n);
        return 1;
    }
}
