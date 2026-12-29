// #347: `p with { }` on a record class kept the static type of the record it copies, so a Pair<Square?> stored in a
// Pair<Square> came out of the copy as a Pair<Square> whose parts nobody checked. Read assumed a square in B. Boom was
// proved, and throws NullReferenceException.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Types.NreApp.Boom()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record NreSquare(int Side)
{
    public int Seven() => 7;
}

[Verifiable]
public sealed record NrePair<T>(T A, T B);

[Verifiable]
public static class NreApp
{
    public static int Read(NrePair<NreSquare> p)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return p.B.Seven();
    }

    public static int Boom()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the copy holds the same nulls.");
        NrePair<NreSquare> p = new NrePair<NreSquare?>(null, null)!;
        var q = p with { };
        return Read(q);
    }
}
