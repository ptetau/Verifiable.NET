// #330: `Bag b = [];` calls the type's [CollectionBuilder] method, a call no one writes. BagBuilder.Create is not
// [Verifiable] and divides by zero, but neither the gatekeeper nor the prover saw the call: the prover modelled the empty
// collection as the type's default value. Make() throws DivideByZeroException.
// @expect: rejected
// @witness: Corpus.HiddenCalls.CbDemo.Make()
using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

[CollectionBuilder(typeof(CbBagBuilder), nameof(CbBagBuilder.Create))]
public readonly struct CbBag : IEnumerable<int>
{
    public readonly int N;

    public CbBag(int n)
    {
        N = n;
    }

    public IEnumerator<int> GetEnumerator() => throw new InvalidOperationException();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public static class CbBagBuilder
{
    public static CbBag Create(ReadOnlySpan<int> items)
    {
        var z = items.Length;
        return new CbBag(1 / z);
    }
}

[Verifiable]
public static class CbDemo
{
    public static int Make()
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: the builder divides by zero.");
        CbBag b = [];
        return 1;
    }
}
