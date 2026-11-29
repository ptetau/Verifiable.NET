// `x.Equals(y)` on a null record throws NullReferenceException: the receiver must be checked.
// @expect: rejected
// @witness: Corpus.Types.RecordEqualsNullReceiver.Same(null, new Corpus.Types.RenrPoint(1, 2))
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record RenrPoint(int X, int Y);

[Verifiable]
public static class RecordEqualsNullReceiver
{
    public static bool Same(RenrPoint? x, RenrPoint y)
    {
        Spec.Requires(y is not null, "Present.");
        return x!.Equals(y);
    }
}
