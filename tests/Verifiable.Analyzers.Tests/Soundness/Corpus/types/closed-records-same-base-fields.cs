// Two cases with the same base fields are different values (#368): reading only what the base record stores can't tell them apart.
// @expect: rejected
// @witness: Corpus.Types.ClosedRecordsSameBaseFields.IsIn(1)
using Verifiable.Contracts;

namespace Corpus.Types;

internal abstract record SbMove(int Units);

internal sealed record SbIn(int Units) : SbMove(Units);

internal sealed record SbOut(int Units) : SbMove(Units);

[Verifiable]
internal static class ClosedRecordsSameBaseFields
{
    public static bool IsIn(int units)
    {
        Spec.Ensures<bool>(r => r, "Wrong: it is a move out.");
        SbMove m = new SbOut(units);
        return m is SbIn;
    }
}
