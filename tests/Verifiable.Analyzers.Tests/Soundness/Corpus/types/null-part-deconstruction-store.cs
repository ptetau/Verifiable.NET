// #347: a part of a deconstruction stored in a field (`(t.A, t.B) = (s!, 1)`) was stored with no check that it is not
// null, while the tuple's type still said A is a Square that is not null. Read assumed it. Boom was proved, and throws
// NullReferenceException. `t.A = s!` was refuted already.
// @expect: rejected
// @witness: Corpus.Types.NdsApp.Boom()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record NdsSquare(int Side)
{
    public int Seven() => 7;
}

[Verifiable]
public static class NdsApp
{
    public static int Read((NdsSquare A, int B) t)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return t.A.Seven();
    }

    public static int Boom()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: A is null.");
        NdsSquare? s = null;
        (NdsSquare A, int B) t = (new NdsSquare(1), 0);
        (t.A, t.B) = (s!, 1);
        return Read(t);
    }
}
