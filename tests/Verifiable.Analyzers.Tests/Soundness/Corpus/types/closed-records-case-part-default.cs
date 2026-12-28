// The rules of a case's parts are assumed too, so a `default` of a part breaks them (#368).
// @expect: rejected
// @witness: Corpus.Types.CrDefaultProgram.Run()
using Verifiable.Contracts;

namespace Corpus.Types;

[TypeAlias<int>("Counts are positive.")]
public readonly partial record struct CrDefaultCount
{
    public static bool IsValid(int value) => value > 0;
}

[Verifiable]
internal sealed record CrDefaultOwner(int Age);

[Verifiable]
internal abstract record CrDefaultPayment;

[Verifiable]
internal sealed record CrDefaultCash(int Amount, CrDefaultCount Notes) : CrDefaultPayment
{
    [Invariant]
    public bool Positive => Amount > 0;
}

[Verifiable]
internal sealed record CrDefaultCard(CrDefaultOwner Holder, int Amount) : CrDefaultPayment;

[Verifiable]
internal static class CrDefaultProgram
{
    public static int Notes(CrDefaultPayment p)
    {
        Spec.Ensures<int>(r => r >= 0, "Never negative.");
        return p is CrDefaultCash c ? 10 / c.Notes.Value : 0;
    }

    public static int Run()
    {
        Spec.Ensures<int>(r => r >= 0, "Never negative.");
        return Notes(new CrDefaultCash(1, default));
    }
}
