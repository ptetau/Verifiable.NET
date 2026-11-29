// `with` replaces an init-only property that is not in the primary constructor and keeps the others.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed record WInit(int A)
{
    public int B { get; init; }
}

[Verifiable]
public static class WithInit
{
    public static WInit Bump(WInit p)
    {
        Spec.Requires(p is not null, "Present.");
        Spec.Ensures<WInit>(r => r.B == 2 && r.A == p.A, "B replaced, A kept");
        return p with { B = 2 };
    }
}
