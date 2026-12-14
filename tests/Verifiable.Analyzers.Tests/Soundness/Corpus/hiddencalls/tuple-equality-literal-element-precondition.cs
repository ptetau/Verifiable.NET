// #349 (review of #352): `a == (0, 1)` on a (TlW, int) converts a's first element to int with TlW's [Verifiable] implicit
// operator. The comparison was refused only by a solver sort error; it now lowers the conversion, whose precondition
// F(0) breaks.
// @expect: rejected
// @witness: Corpus.HiddenCalls.TlDemo.F(0)
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

[Verifiable]
public readonly struct TlW
{
    public TlW(int v) { V = v; }

    public int V { get; }

    public static implicit operator int(TlW w)
    {
        Spec.Requires(w.V > 0, "positive");
        return w.V;
    }
}

[Verifiable]
public static class TlDemo
{
    public static int F(int x)
    {
        Spec.Ensures<int>(r => r == 1, "one");
        (TlW, int) a = (new TlW(x), 1);
        return a == (0, 1) ? 1 : 1;
    }
}
