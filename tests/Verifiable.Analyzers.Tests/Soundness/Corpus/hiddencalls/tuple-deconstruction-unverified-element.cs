// #349: `(TdW a, int b) = t` stores the first item of t in a TdW, which runs TdW's implicit operator. It is not
// [Verifiable] and throws, and the deconstruction shows no operation for it. F() throws InvalidOperationException.
// @expect: rejected
// @witness: Corpus.HiddenCalls.TdDemo.F()
using System;
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

[Verifiable]
public readonly record struct TdW(int V)
{
    [Unverifiable]
    public static implicit operator TdW(int v) => throw new InvalidOperationException("never checked");
}

[Verifiable]
public static class TdDemo
{
    public static int F()
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: the deconstruction runs TdW's operator, which throws.");
        (int, int) t = (1, 2);
        (TdW a, int b) = t;
        return 1;
    }
}
