// A `foreach` calls GetEnumerator, MoveNext and Current, none of which is written. Here they are code of types that are
// not [Verifiable], and MoveNext throws; the gatekeeper never saw them and the prover trusted them. Count(new FuBag())
// throws InvalidOperationException.
// @expect: rejected
// @witness: Corpus.HiddenCalls.FuDemo.Count(new Corpus.HiddenCalls.FuBag())
using System;
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

public sealed class FuBag
{
    public FuWalker GetEnumerator() => new FuWalker();
}

public sealed class FuWalker
{
    public int Current => 1;

    public bool MoveNext() => throw new InvalidOperationException("unchecked");
}

[Verifiable]
public static class FuDemo
{
    public static int Count(FuBag bag)
    {
        Spec.Requires(bag is not null, "A bag.");
        Spec.Ensures<int>(r => r >= 0, "Wrong: MoveNext throws.");
        var n = 0;
        foreach (var x in bag)
        {
            Spec.LoopInvariant(n >= 0, "Counting.");
            n = 0;
        }

        return n;
    }
}
