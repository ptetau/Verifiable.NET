// #303 review (F3): `Square? this[byte i] => null` was a Z3 sort error (VER103), because the body was the bare `null`, not
// the null converted to the indexer's type. The read is now the modelled null, so a claim that it is a square is refuted
// (proved-member-body-conversion.cs proves that it is null).
// @expect: rejected
// @witness: Corpus.Calls.IbnApp.Size()
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public sealed record IbnSquare(int Size);

[Verifiable]
public sealed record IbnH(int N)
{
    public IbnSquare? this[byte i] => null;
}

[Verifiable]
public static class IbnApp
{
    public static int Size()
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: the indexer gives null.");
        return new IbnH(1)[(byte)0]!.Size;
    }
}
