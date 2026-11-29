// Reading a static readonly field of a class that is not [Verifiable] runs its static constructor first: here it throws.
// A [Verifiable] method must not run it unseen. (Before #146 the read counted as a plain constant.)
// @expect: rejected
// @witness: Corpus.Calls.R3UntrustedStaticCtor.Read(1)
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

public static class Config3s
{
    public static readonly int Limit;

    static Config3s()
    {
        if (DateTime.UtcNow.Ticks > 0) throw new InvalidOperationException("No configuration.");
        Limit = 1;
    }
}

[Verifiable]
public static class R3UntrustedStaticCtor
{
    public static int Read(int x)
    {
        Spec.Requires(x >= 0, "Not negative.");
        return Config3s.Limit;
    }
}
