// #347: `with` on a record class kept the static type of the record it copies. A Pair<Square?> stored in a Pair<Square>
// (`p = new Pair<Square?>(null, null)!`) copied with `p with { A = ... }` was a Pair<Square>, so the check that a value
// handed to Read has a square in B saw nothing to check, while Read assumed one. Boom was proved, and throws
// NullReferenceException: the copy keeps B as it was, null.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Types.NrwApp.Boom()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record NrwSquare(int Side)
{
    public int Seven() => 7;
}

[Verifiable]
public sealed record NrwPair<T>(T A, T B);

[Verifiable]
public static class NrwApp
{
    public static int Read(NrwPair<NrwSquare> p)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return p.B.Seven();
    }

    public static int Boom()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: B is still null in the copy.");
        NrwPair<NrwSquare> p = new NrwPair<NrwSquare?>(null, null)!;
        var q = p with { A = new NrwSquare(1) };
        return Read(q);
    }
}
