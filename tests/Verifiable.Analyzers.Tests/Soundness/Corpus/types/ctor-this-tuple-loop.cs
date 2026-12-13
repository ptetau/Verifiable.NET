// #347 (review of #351): the same with `this` kept in a tuple carried round the loop. The first version of #351 proved
// Boom, which throws NullReferenceException.
// @expect: rejected
// @witness: Corpus.Types.CttApp.Boom(1)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record CttSquare(int Side)
{
    public int Seven() => 7;
}

[Verifiable]
public sealed record CttHolder
{
    public CttSquare S { get; }

    public int N { get; }

    public CttHolder(int n)
    {
        Spec.Requires(n >= 1 && n <= 3, "A few passes.");
        (CttHolder H, int K) t = (this, n);
        var r = 7;
        while (t.K > 0)
        {
            Spec.Decreases(t.K, "K counts down.");
            r = t.H.S.Seven();
            t = (t.H, t.K - 1);
        }

        S = new CttSquare(r);
        N = r;
    }
}

[Verifiable]
public static class CttApp
{
    public static int Boom(int n)
    {
        Spec.Requires(n >= 1 && n <= 3, "A few passes.");
        Spec.Ensures<int>(r => r >= 0, "Wrong: the constructor throws.");
        var h = new CttHolder(n);
        return 1;
    }
}
