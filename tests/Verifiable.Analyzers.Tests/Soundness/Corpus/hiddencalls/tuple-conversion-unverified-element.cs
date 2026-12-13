// #349: `(TcW, int) u = t` converts the tuple element by element, and the first element runs TcW's implicit operator,
// which is not [Verifiable] and throws. Roslyn shows one Conversion of the tuple that is not user-defined, so neither the
// gatekeeper, nor the prover, nor the call graph saw the operator. F() throws InvalidOperationException.
// @expect: rejected
// @witness: Corpus.HiddenCalls.TcDemo.F()
using System;
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

[Verifiable]
public readonly record struct TcW(int V)
{
    [Unverifiable]
    public static implicit operator TcW(int v) => throw new InvalidOperationException("never checked");
}

[Verifiable]
public static class TcDemo
{
    public static int F()
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: the conversion of the tuple runs TcW's operator, which throws.");
        (int, int) t = (1, 2);
        (TcW, int) u = t;
        return 1;
    }
}
