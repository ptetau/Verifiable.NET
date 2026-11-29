// `new Fussy3d(v)` runs the member initializers of a class that is not [Verifiable]: here one calls a helper that throws.
// A [Verifiable] method must not run that code unseen (VER006).
// @expect: rejected
// @witness: Corpus.Calls.R3UntrustedCtorInit.Make(1)
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

public sealed class Fussy3d(int v)
{
    public int V { get; } = Check(v);

    private static int Check(int v) => v > 0 ? throw new InvalidOperationException("Not today.") : v;
}

[Verifiable]
public static class R3UntrustedCtorInit
{
    public static int Make(int v)
    {
        Spec.Requires(v >= 0, "Not negative.");
        var f = new Fussy3d(v);
        return v;
    }
}
