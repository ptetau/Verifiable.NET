// The same shape with a [Verifiable] Dispose whose body is safe: still proved and still trusted.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public readonly struct GoodResource : IDisposable
{
    public void Dispose()
    {
        var z = 1;
        _ = 1 / z;
    }
}

[Verifiable]
public static class VerifiableDispose
{
    public static int Run()
    {
        Spec.Ensures<int>(r => r == 0, "Returns zero.");
        using var r = new GoodResource();
        return 0;
    }
}
