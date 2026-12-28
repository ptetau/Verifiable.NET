// A case's part is not null where its type says so, so a null put there is refused (#368).
// @expect: rejected
// @witness: Corpus.Types.CrNullProgram.Run()
using Verifiable.Contracts;

namespace Corpus.Types;

[TypeAlias<int>("Counts are positive.")]
public readonly partial record struct CrNullCount
{
    public static bool IsValid(int value) => value > 0;
}

[Verifiable]
internal sealed record CrNullOwner(int Age);

[Verifiable]
internal abstract record CrNullPayment;

[Verifiable]
internal sealed record CrNullCash(int Amount, CrNullCount Notes) : CrNullPayment
{
    [Invariant]
    public bool Positive => Amount > 0;
}

[Verifiable]
internal sealed record CrNullCard(CrNullOwner Holder, int Amount) : CrNullPayment;

[Verifiable]
internal static class CrNullProgram
{
    public static int Age(CrNullPayment p) => p is CrNullCard c ? c.Holder.Age : 0;

    public static int Run() => Age(new CrNullCard(null!, 1));
}
