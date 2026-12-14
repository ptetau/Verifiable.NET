// #349: TrW's implicit operator calls TrDemo.Go, which converts a tuple and so runs the operator again. The call graph
// took its calls from ExecutedCalls, which did not list an operator run inside a conversion of a tuple, so the cycle went
// unseen and no Spec.Decreases was asked for. Go() never returns (stack overflow).
// @expect: rejected
// @witness: Corpus.HiddenCalls.TrDemo.Go()
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

[Verifiable]
public readonly record struct TrW(int V)
{
    public static implicit operator TrW(int v) => new(TrDemo.Go());
}

[Verifiable]
public static class TrDemo
{
    public static int Go()
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: Go and TrW's operator call each other forever.");
        (int, int) t = (1, 2);
        (TrW, int) u = t;
        return 1;
    }
}
