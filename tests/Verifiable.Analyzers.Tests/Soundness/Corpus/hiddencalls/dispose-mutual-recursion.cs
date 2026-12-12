// #317: A.Dispose uses a B and B.Dispose uses an A, so disposing either never ends. The call graph walked only the calls
// written in the source, not the Dispose a `using` makes on the way out, so no Spec.Decreases was asked for.
// NeverReturns() never returns (stack overflow).
// @expect: rejected
// @witness: Corpus.HiddenCalls.DmrDemo.NeverReturns()
using System;
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

[Verifiable]
public readonly struct DmrA : IDisposable
{
    public void Dispose()
    {
        using var b = new DmrB();
    }
}

[Verifiable]
public readonly struct DmrB : IDisposable
{
    public void Dispose()
    {
        using var a = new DmrA();
    }
}

[Verifiable]
public static class DmrDemo
{
    public static int NeverReturns()
    {
        Spec.Ensures<int>(r => r == 42, "Wrong: DmrA.Dispose never returns.");
        using var a = new DmrA();
        return 42;
    }
}
