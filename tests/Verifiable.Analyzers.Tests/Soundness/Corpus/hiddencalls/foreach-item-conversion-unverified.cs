// #349: `foreach (FcW w in xs)` converts each item to FcW, which runs FcW's implicit operator. It is not [Verifiable] and
// throws. The foreach shows no operation for the conversion, so the gatekeeper did not list it. F() throws
// InvalidOperationException.
// @expect: rejected
// @witness: Corpus.HiddenCalls.FcDemo.F()
using System;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

[Verifiable]
public readonly record struct FcW(int V)
{
    [Unverifiable]
    public static implicit operator FcW(int v) => throw new InvalidOperationException("never checked");
}

[Verifiable]
public static class FcDemo
{
    public static int F()
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: the foreach runs FcW's operator, which throws.");
        var xs = ImmutableArray.Create(1);
        foreach (FcW w in xs)
        {
            Spec.LoopInvariant(true, "Nothing to keep.");
        }

        return 1;
    }
}
