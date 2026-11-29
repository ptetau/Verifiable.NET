// CtorAbsOk promises X > 0 for a positive x, which both branches keep.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record CtorAbsOk
{
    public int X { get; }

    public CtorAbsOk(int x)
    {
        Spec.Requires(x > -1000 && x < 1000, "A small value.");
        Spec.EnsuresWhen(x > 0, X > 0, "A positive value stays positive.");
        Spec.Ensures(X >= 0, "X is never negative.");
        if (x > 0) X = x; else X = -x;
    }
}
