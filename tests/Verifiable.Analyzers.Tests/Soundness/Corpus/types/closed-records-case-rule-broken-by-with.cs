// `with` makes a new value of the case, which must keep the case's rule where it becomes the base record (#368).
// @expect: rejected
// @witness: Corpus.Types.CrWithProgram.Run(0)
using Verifiable.Contracts;

namespace Corpus.Types;

[TypeAlias<int>("Counts are positive.")]
public readonly partial record struct CrWithCount
{
    public static bool IsValid(int value) => value > 0;
}

[Verifiable]
internal sealed record CrWithOwner(int Age);

[Verifiable]
internal abstract record CrWithPayment;

[Verifiable]
internal sealed record CrWithCash(int Amount, CrWithCount Notes) : CrWithPayment
{
    [Invariant]
    public bool Positive => Amount > 0;
}

[Verifiable]
internal sealed record CrWithCard(CrWithOwner Holder, int Amount) : CrWithPayment;

[Verifiable]
internal static class CrWithProgram
{
    public static int Taken(CrWithPayment p)
    {
        Spec.Ensures<int>(r => r > 0, "Every payment counts.");
        return p is CrWithCash c ? c.Amount : 1;
    }

    public static int Run(int amount)
    {
        Spec.Ensures<int>(r => r > 0, "Every payment counts.");
        var good = new CrWithCash(1, new CrWithCount(1));
        return Taken(good with { Amount = amount });
    }
}
