// `r!` only silences the compiler: the local still holds null, and reading its member throws.
// @expect: rejected
// @witness: Corpus.Types.NullGuardForgiven.Read(null)
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed record NgFlag3(bool Value);

[Verifiable]
public static class NullGuardForgiven
{
    public static bool Read(NgFlag3? r)
    {
        Spec.Ensures<bool>(x => x, "Always true.");
        NgFlag3 nonNull = r!;
        return nonNull.Value == nonNull.Value;
    }
}
