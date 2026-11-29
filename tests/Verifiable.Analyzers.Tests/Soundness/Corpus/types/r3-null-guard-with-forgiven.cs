// `with` on a null record throws; the null reached a non-nullable local through `!`.
// @expect: rejected
// @witness: Corpus.Types.NullGuardWith.Copy(null)
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed record NgFlag4(bool Value);

[Verifiable]
public static class NullGuardWith
{
    public static bool Copy(NgFlag4? r)
    {
        Spec.Ensures<bool>(x => x, "Always true.");
        NgFlag4 nonNull = r!;
        var c = nonNull with { Value = true };
        return c.Value;
    }
}
