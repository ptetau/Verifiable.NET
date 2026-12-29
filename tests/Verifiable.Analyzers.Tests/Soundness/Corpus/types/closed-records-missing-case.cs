// A switch over a closed family that forgets a case throws for it (#368).
// @expect: rejected
// @witness: Corpus.Types.ClosedRecordsMissingCase.Run()
using Verifiable.Contracts;

namespace Corpus.Types;

internal abstract record McPayment;

internal sealed record McCash(int Amount) : McPayment;

internal sealed record McCard(int Amount) : McPayment;

[Verifiable]
internal static class ClosedRecordsMissingCase
{
    public static int Run() => Taken(new McCard(1));

    public static int Taken(McPayment p)
    {
        Spec.Ensures<int>(r => r == 1 || r != 1, "Returns a number.");
        return p switch
        {
            McCash c => c.Amount,
        };
    }
}
