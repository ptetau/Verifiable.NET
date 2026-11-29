// Dispose needs N != 0 (it divides by N), but the using statement calls it on the way out with N == 0.
// @expect: rejected
// @witness: Corpus.Control.UsingDispose.Run(0)
using System;
using Verifiable.Contracts;

namespace Corpus.Control;

[Verifiable]
public readonly record struct Lease(int N) : IDisposable
{
    public void Dispose()
    {
        Spec.Requires(N != 0, "Dispose divides by N.");
        _ = 100 / N;
    }
}

[Verifiable]
public static class UsingDispose
{
    public static int Run(int n)
    {
        Spec.Requires(n >= 0 && n <= 10, "Small inputs.");
        Spec.Ensures<int>(r => r == n, "Returns n.");
        using (var lease = new Lease(n))
        {
            return lease.N;
        }
    }
}
