// The rule of one case says nothing of another (#368): a card's amount may be zero.
// @expect: rejected
// @witness: Corpus.Types.CrOtherProgram.Run()
using Verifiable.Contracts;

namespace Corpus.Types;

[TypeAlias<int>("Counts are positive.")]
public readonly partial record struct CrOtherCount
{
    public static bool IsValid(int value) => value > 0;
}

[Verifiable]
internal sealed record CrOtherOwner(int Age);

[Verifiable]
internal abstract record CrOtherPayment;

[Verifiable]
internal sealed record CrOtherCash(int Amount, CrOtherCount Notes) : CrOtherPayment
{
    [Invariant]
    public bool Positive => Amount > 0;
}

[Verifiable]
internal sealed record CrOtherCard(CrOtherOwner Holder, int Amount) : CrOtherPayment;

[Verifiable]
internal static class CrOtherProgram
{
    private static int Taken(CrOtherPayment p)
    {
        Spec.Ensures<int>(r => r > 0, "Not true of a card.");
        return p switch
        {
            CrOtherCash c => c.Amount,
            CrOtherCard card => card.Amount,
        };
    }

    public static int Run()
    {
        Spec.Ensures<int>(r => r > 0, "Not true of a card.");
        return Taken(new CrOtherCard(new CrOtherOwner(1), 0));
    }
}
