// A correct program: a record with no fields still has a non-null value distinct from null.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed record UnitTag;

[Verifiable]
public static class UnitTagNull
{
    public static bool Fresh(int x)
    {
        Spec.Ensures<bool>(r => r, "A new object is never null.");
        UnitTag? a = x > 0 ? new UnitTag() : new UnitTag();
        return a != null;
    }
}
