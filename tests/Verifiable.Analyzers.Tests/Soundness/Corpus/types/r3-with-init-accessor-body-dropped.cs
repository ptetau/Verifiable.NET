// `with` runs an init accessor with a body; the old model dropped the assignment, so it "proved" C unchanged (#104).
// @expect: rejected
// @witness: Corpus.Types.WithInitBody.Set(1)
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed record WBody(int A)
{
    private readonly int _c;
    public int C { get => _c; init => _c = value * 2; }
}

[Verifiable]
public static class WithInitBody
{
    public static WBody Keep(WBody p)
    {
        Spec.Requires(p is not null, "Present.");
        Spec.Ensures<WBody>(r => r.C == p.C, "C unchanged");
        return p with { C = 2 };
    }

    public static int Set(int a)
    {
        Spec.Ensures<int>(r => r == 0, "C is still zero");
        return Keep(new WBody(a)).C;
    }
}
