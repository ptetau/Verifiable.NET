// A case that is not sealed can have a record of its own derived from it (#368), so the family is not closed.
// @expect: rejected
// @no-witness: refused because the family is open; this program itself does not go wrong.
using Verifiable.Contracts;

namespace Corpus.Types;

internal abstract record NsPayment;

internal record NsCash(int Amount) : NsPayment;

internal sealed record NsCard(int Amount) : NsPayment;

[Verifiable]
internal static class ClosedRecordsCaseNotSealed
{
    public static int Taken(NsPayment p)
    {
        Spec.Ensures<int>(r => r == 1 || r != 1, "Returns a number.");
        return p switch
        {
            NsCash c => c.Amount,
            NsCard c => c.Amount,
        };
    }
}
