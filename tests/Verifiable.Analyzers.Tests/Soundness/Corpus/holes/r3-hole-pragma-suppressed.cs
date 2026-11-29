// VER408 (a hole) and the VER006 that comes with it are not among the checks VER107 guards, so a `#pragma` hides the
// hole: the method builds with no error and throws "Unfilled Spec.Hole" at run time.
// @expect: rejected
// @witness: Corpus.Holes.R3HolePragma.Fee(1)
// @known-bug: `#pragma warning disable VER408, VER006` ships an unfilled Spec.Hole without any error (VER107 only guards VER101-VER107)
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
