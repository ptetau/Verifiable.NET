// A `#pragma` that hides a hole (VER408) is itself an error: VER107 guards every Verifiable error, not only VER101-VER107
// (#85). Without that, the method built with no error and threw "Unfilled Spec.Hole" at run time.
// @expect: rejected
// @witness: Corpus.Holes.R3HolePragma.Fee(1)
using Verifiable.Contracts;

namespace Corpus.Holes;

[Verifiable]
public static class R3HolePragma
{
    public static int Fee(int x)
    {
        Spec.Requires(x >= 0 && x <= 1000, "A small amount.");
        Spec.Ensures<int>(r => r >= 0, "Fees are never negative.");
#pragma warning disable VER408, VER006
        return Spec.Hole<int>("C1");
#pragma warning restore VER408, VER006
    }
}
