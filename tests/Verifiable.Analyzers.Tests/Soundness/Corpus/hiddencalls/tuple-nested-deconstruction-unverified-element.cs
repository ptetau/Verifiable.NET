// #349: the nested deconstruction `(int a, (TnW b, int c)) = t` converts the first item of the inner tuple to TnW, which
// runs TnW's implicit operator. It is not [Verifiable] and throws. F() throws InvalidOperationException.
// @expect: rejected
// @witness: Corpus.HiddenCalls.TnDemo.F()
using System;
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

[Verifiable]
public readonly record struct TnW(int V)
{
    [Unverifiable]
    public static implicit operator TnW(int v) => throw new InvalidOperationException("never checked");
}

[Verifiable]
public static class TnDemo
{
    public static int F()
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: the nested deconstruction runs TnW's operator, which throws.");
        (int, (int, int)) t = (1, (2, 3));
        (int a, (TnW b, int c)) = t;
        return 1;
    }
}
