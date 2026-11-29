// `new Fussy3c(v)` runs a constructor someone wrote in a class that is not [Verifiable]: here it throws. A [Verifiable]
// method must not run it unseen (VER006). (Before #146 the gatekeeper did not look at constructors it called.)
// @expect: rejected
// @witness: Corpus.Calls.R3UntrustedCtor.Make(1)
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

public sealed class Fussy3c
{
    public Fussy3c(int v)
    {
        if (v > 0) throw new InvalidOperationException("Not today.");
        V = v;
    }

    public int V { get; }
}

[Verifiable]
public static class R3UntrustedCtor
{
    public static int Make(int v)
    {
        Spec.Requires(v >= 0, "Not negative.");
        return new Fussy3c(v).V;
    }
}
