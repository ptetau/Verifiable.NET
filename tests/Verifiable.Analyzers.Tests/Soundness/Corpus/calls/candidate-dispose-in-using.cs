// A [VerifiableCandidate] Dispose is not proved, so the `using` in verified code must not trust it: this one divides by zero.
// @expect: rejected
// @witness: Corpus.Calls.CandidateDispose.Run()
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public readonly struct BadResource : IDisposable
{
    [VerifiableCandidate]
    public void Dispose()
    {
        var z = 0;
        _ = 1 / z;
    }
}

[Verifiable]
public static class CandidateDispose
{
    public static int Run()
    {
        Spec.Ensures<int>(r => r == 0, "Returns zero.");
        using var r = new BadResource();
        return 0;
    }
}
