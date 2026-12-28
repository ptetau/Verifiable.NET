// A case that holds the family again (#368) is refused for now: its model would not say what is inside.
// @expect: rejected
// @no-witness: refused because the case holds the family; this program itself does not go wrong.
using Verifiable.Contracts;

namespace Corpus.Types;

internal abstract record HiExpr;

internal sealed record HiNumber(int Value) : HiExpr;

internal sealed record HiNegate(HiExpr Of) : HiExpr;

[Verifiable]
internal static class ClosedRecordsHoldsItself
{
    public static bool IsNumber(HiExpr e)
    {
        Spec.Ensures<bool>(r => r || !r, "Answers.");
        return e is HiNumber;
    }
}
