// A record with no fields has one value; null must not be that value, or any UnitTag? would be non-null.
// @expect: rejected
// @witness: Corpus.Types.UnitTagSteal.NeverNull(null)
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed record UnitTag2;

[Verifiable]
public static class UnitTagSteal
{
    public static bool NeverNull(UnitTag2? a)
    {
        Spec.Ensures<bool>(r => r, "Claims a is never null.");
        var t = new UnitTag2();
        return a == t;
    }
}
