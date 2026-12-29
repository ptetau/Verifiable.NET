// Another assembly can derive a record from a public abstract one (#368), also past a private constructor (through the
// copy constructor), so a switch over the cases here may meet a value that is none of them.
// @expect: rejected
// @no-witness: the value that makes the switch throw is a record of another assembly.
using Verifiable.Contracts;

namespace Corpus.Types;

public abstract record PbPayment
{
    private PbPayment()
    {
    }

    public sealed record Cash(int Amount) : PbPayment;

    public sealed record Card(int Amount) : PbPayment;
}

[Verifiable]
public static class ClosedRecordsPublicBase
{
    public static int Taken(PbPayment p)
    {
        Spec.Ensures<int>(r => r == 1 || r != 1, "Returns a number.");
        return p switch
        {
            PbPayment.Cash c => c.Amount,
            PbPayment.Card c => c.Amount,
        };
    }
}
