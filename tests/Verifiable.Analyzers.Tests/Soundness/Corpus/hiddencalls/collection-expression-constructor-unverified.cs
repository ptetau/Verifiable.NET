// #330: `CcBag b = [];` runs CcBag's parameterless constructor, a call no one writes. The constructor is not
// [Verifiable] and divides by zero, but neither the gatekeeper nor the prover saw the call. Make() throws
// DivideByZeroException.
// @expect: rejected
// @witness: Corpus.HiddenCalls.CcDemo.Make()
using System;
using System.Collections;
using System.Collections.Generic;
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

public sealed class CcBag : IEnumerable<int>
{
    public CcBag()
    {
        var z = 0;
        _ = 1 / z;
    }

    public void Add(int x)
    {
    }

    public IEnumerator<int> GetEnumerator() => throw new InvalidOperationException();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

[Verifiable]
public static class CcDemo
{
    public static int Make()
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: the constructor divides by zero.");
        CcBag b = [];
        return 1;
    }
}
