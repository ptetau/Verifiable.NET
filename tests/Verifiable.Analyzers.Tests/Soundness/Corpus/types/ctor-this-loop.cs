// #347 (review of #351): a constructor that copies `this` before it stores S, and carries the copy round a loop
// reading S, had the copy's S assumed non-null at the loop head from its type by the first version of #351. Boom was
// then proved, and throws NullReferenceException: S is still null when the loop reads it. Using the object being built
// as a value is refused.
// @expect: rejected
// @witness: Corpus.Types.CtlApp.Boom(1)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record CtlSquare(int Side)
{
    public int Seven() => 7;
}

[Verifiable]
public sealed record CtlHolder
{
    public CtlSquare S { get; }

    public int N { get; }

    public CtlHolder(int n)
    {
        Spec.Requires(n >= 1 && n <= 3, "A few passes.");
        var me = this;
        var k = n;
        var r = 7;
        while (k > 0)
        {
            Spec.Decreases(k, "k counts down.");
            r = me.S.Seven();
            if (k == 1000)
            {
                me = this;
            }

            k--;
        }

        S = new CtlSquare(r);
        N = r;
    }
}

[Verifiable]
public static class CtlApp
{
    public static int Boom(int n)
    {
        Spec.Requires(n >= 1 && n <= 3, "A few passes.");
        Spec.Ensures<int>(r => r >= 0, "Wrong: the constructor throws.");
        var h = new CtlHolder(n);
        return 1;
    }
}
