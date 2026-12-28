// A value handed on as the base record must keep the rule of the case it is (#368): the code it goes to assumes it.
// @expect: rejected
// @witness: Corpus.Types.CrBrokenProgram.Run(0)
using Verifiable.Contracts;

namespace Corpus.Types;

[TypeAlias<int>("Counts are positive.")]
public readonly partial record struct CrBrokenCount
{
    public static bool IsValid(int value) => value > 0;
}

[Verifiable]
internal sealed record CrBrokenOwner(int Age);

[Verifiable]
internal abstract record CrBrokenPayment;

[Verifiable]
internal sealed record CrBrokenCash(int Amount, CrBrokenCount Notes) : CrBrokenPayment
{
    [Invariant]
    public bool Positive => Amount > 0;
}

[Verifiable]
internal sealed record CrBrokenCard(CrBrokenOwner Holder, int Amount) : CrBrokenPayment;

[Verifiable]
internal static class CrBrokenProgram
{
    public static int Taken(CrBrokenPayment p)
    {
        Spec.Ensures<int>(r => r > 0, "Every payment counts.");
        return p is CrBrokenCash c ? c.Amount : 1;
    }

    public static int Run(int amount)
    {
        Spec.Ensures<int>(r => r > 0, "Every payment counts.");
        return Taken(new CrBrokenCash(amount, new CrBrokenCount(1)));
    }
}
