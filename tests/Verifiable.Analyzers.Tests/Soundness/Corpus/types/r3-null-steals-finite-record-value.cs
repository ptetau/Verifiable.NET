// null is not a value of the record: building BoolFlag(true) must not force null to be BoolFlag(false), so a non-null flag can still be false.
// @expect: rejected
// @witness: Corpus.Types.NullSteal.Steal(new Corpus.Types.BoolFlag(false))
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed record BoolFlag(bool Value);

[Verifiable]
public static class NullSteal
{
    public static bool Steal(BoolFlag? f)
    {
        Spec.Ensures<bool>(r => r, "Claims every non-null flag is set.");
        var t = new BoolFlag(true);
        if (f == null) return t.Value;
        return f.Value;
    }
}
