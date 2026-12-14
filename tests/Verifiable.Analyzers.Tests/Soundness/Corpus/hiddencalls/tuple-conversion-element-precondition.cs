// #349: TpP's implicit operator is [Verifiable] and requires a positive value, but a conversion of a tuple ran it with no
// check of its precondition. F(0) converts (0, 1) and breaks the operator's precondition.
// @expect: rejected
// @witness: Corpus.HiddenCalls.TpDemo.F(0)
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

[Verifiable]
public readonly record struct TpP(int V)
{
    public static implicit operator TpP(int v)
    {
        Spec.Requires(v > 0, "A TpP is made from a positive number.");
        return new TpP(v);
    }
}

[Verifiable]
public static class TpDemo
{
    public static int F(int x)
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: x = 0 breaks the precondition of TpP's operator.");
        (int, int) t = (x, 1);
        (TpP, int) u = t;
        return 1;
    }
}
