// The rule of a case's own type is not known after the test (#368): the check where a public method starts follows the
// declared type, the base record. A value made by reflection or by `with` in unchecked code could break it.
// @expect: rejected
// @no-witness: refused because the rule is not assumed; the case's constructor keeps it.
using Verifiable.Contracts;

namespace Corpus.Types;

internal abstract record CrPayment;

[Verifiable]
internal sealed record CrCash(int Amount) : CrPayment
{
    [Invariant]
    public bool Positive() => Amount > 0;
}

[Verifiable]
internal static class ClosedRecordsCaseRule
{
    public static int Taken(CrPayment p)
    {
        Spec.Ensures<int>(r => r > 0, "Not known here.");
        return p switch
        {
            CrCash c => c.Amount,
        };
    }
}
