// #349 (review of #352): `a == a` on a (TeW, int) compares the elements as ints, so C# runs TeW's [Verifiable] implicit
// operator on each element. The comparison stepped over that conversion, and with it the operator's precondition.
// F(0) breaks it.
// @expect: rejected
// @witness: Corpus.HiddenCalls.TeDemo.F(0)
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

[Verifiable]
public readonly struct TeW
{
    public TeW(int v) { V = v; }

    public int V { get; }

    public static implicit operator int(TeW w)
    {
        Spec.Requires(w.V > 0, "positive");
        return w.V;
    }
}

[Verifiable]
public static class TeDemo
{
    public static int F(int x)
    {
        Spec.Ensures<int>(r => r == 1, "one");
        (TeW, int) a = (new TeW(x), 1);
        return a == a ? 1 : 1;
    }
}
