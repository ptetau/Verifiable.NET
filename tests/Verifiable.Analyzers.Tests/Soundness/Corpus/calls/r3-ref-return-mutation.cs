// A ref return hands out an alias to storage: assigning through it changes b.X behind the prover's back.
// (Before #146 ref returns were not refused, and `Slot(b) = 7` was not seen as a mutation.)
// @expect: rejected
// @witness: Corpus.Calls.R3RefReturn.Read(new Corpus.Calls.Box3r())
using Verifiable.Contracts;

namespace Corpus.Calls;

public sealed class Box3r
{
    public int X;
}

[Verifiable]
public static class R3RefReturn
{
    public static ref int Slot(Box3r b) => ref b.X;

    public static int Read(Box3r b)
    {
        Spec.Requires(b.X == 0, "Starts at zero.");
        Spec.Ensures<int>(r => r == 0, "Nothing changed it.");
        Slot(b) = 7;
        return b.X;
    }
}
