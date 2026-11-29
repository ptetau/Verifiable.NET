// A using declaration calls Dispose where its scope ends; Dispose needs N != 0, and n == 0 reaches it.
// @expect: rejected
// @witness: Corpus.Control.UsingVarDispose.Run(0)
using System;
using Verifiable.Contracts;

namespace Corpus.Control;

[Verifiable]
public sealed record Handle(int N) : IDisposable
{
    public void Dispose()
    {
        Spec.Requires(N != 0, "Dispose divides by N.");
        _ = 100 / N;
    }
}

[Verifiable]
public static class UsingVarDispose
{
    public static void Run(int n)
    {
        Spec.Requires(n >= 0 && n <= 10, "Small inputs.");
        using var handle = new Handle(n);
        _ = handle.N + 1;
    }
}
