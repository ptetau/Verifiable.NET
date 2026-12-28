// The amount of the wrong case (#368): a card is not cash, so the second arm runs.
// @expect: rejected
// @witness: Corpus.Types.ClosedRecordsOtherCaseValue.Taken(5)
using Verifiable.Contracts;

namespace Corpus.Types;

internal abstract record OcPayment;

internal sealed record OcCash(int Amount) : OcPayment;

internal sealed record OcCard(int Amount) : OcPayment;

[Verifiable]
internal static class ClosedRecordsOtherCaseValue
{
    public static int Taken(int amount)
    {
        Spec.Requires(amount == 5, "Five.");
        Spec.Ensures<int>(r => r == amount, "Wrong: a card gives 0.");
        OcPayment p = new OcCard(amount);
        return p switch
        {
            OcCash c => c.Amount,
            OcCard => 0,
        };
    }
}
