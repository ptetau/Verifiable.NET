// The null check is the wrong way round: the member is read exactly when the receiver is null, which throws.
// @expect: rejected
// @witness: Corpus.Types.NullGuardInverted.Read(null)
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed record NgFlag(bool Value);

[Verifiable]
public static class NullGuardInverted
{
    public static bool Read(NgFlag? r)
    {
        Spec.Ensures<bool>(x => x, "Always true.");
        if (r == null) return r.Value == r.Value;
        return true;
    }
}
