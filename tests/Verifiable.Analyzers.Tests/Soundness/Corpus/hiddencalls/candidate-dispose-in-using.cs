// #315: a `using` calls Dispose on the way out, a call the gatekeeper never sees. A [VerifiableCandidate] Dispose is not
// proved, and the prover accepted it because it only refused code outside any scope. Run() throws DivideByZeroException.
// @expect: rejected
// @witness: Corpus.HiddenCalls.CdDemo.Run()
using System;
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

[Verifiable]
public readonly struct CdResource : IDisposable
{
    [VerifiableCandidate]
    public void Dispose()
    {
        int z = 0;
        _ = 1 / z;
    }
}

[Verifiable]
public static class CdDemo
{
    public static int Run()
    {
        Spec.Ensures<int>(r => r == 0, "Wrong: Dispose divides by zero.");
        using var r = new CdResource();
        return 0;
    }
}
