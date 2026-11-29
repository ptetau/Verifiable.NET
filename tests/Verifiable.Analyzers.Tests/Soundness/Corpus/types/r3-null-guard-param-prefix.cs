// The guard tests another parameter whose name starts with the receiver's name; it says nothing about x being non-null.
// @expect: rejected
// @witness: Corpus.Types.NullGuardPrefix.Read(null, 1)
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed record NgFlag2(bool Value);

[Verifiable]
public static class NullGuardPrefix
{
    public static bool Read(NgFlag2? x, int x2)
    {
        Spec.Ensures<bool>(r => r, "Always true.");
        if (x2 > 0) return x.Value == x.Value;
        return true;
    }
}
