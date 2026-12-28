// Null is no case of a closed family (#368), so a switch that takes every case still throws for it.
// @expect: rejected
// @witness: Corpus.Types.ClosedRecordsNullThrows.Taken(null)
using Verifiable.Contracts;

namespace Corpus.Types;

internal abstract record NtPayment;

internal sealed record NtCash(int Amount) : NtPayment;

[Verifiable]
internal static class ClosedRecordsNullThrows
{
    public static int Taken(NtPayment? p)
    {
        Spec.Ensures<int>(r => r == 1 || r != 1, "Returns a number.");
        return p switch
        {
            NtCash c => c.Amount,
        };
    }
}
