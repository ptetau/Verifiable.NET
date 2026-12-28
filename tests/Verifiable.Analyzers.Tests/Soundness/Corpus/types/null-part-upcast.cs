// #342: a value seen as its base class took the base class's type as written: a Derived<Square?> stored in a
// Base<Square> (`Base<Square> b = d!`) was a Base<Square>, so the check that a value handed to Read has a square in V
// saw nothing to check, while Read assumed one. Boom was proved, and throws NullReferenceException for a Derived<Square?>
// holding null.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Types.NpuApp.Boom(new Corpus.Types.NpuDerived<Corpus.Types.NpuSquare?>(null, 1))
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record NpuSquare(int Side)
{
    public int Seven() => 7;
}

[Verifiable]
public record NpuBase<T>(T V);

[Verifiable]
public sealed record NpuDerived<T>(T V, int K) : NpuBase<T>(V);

[Verifiable]
public static class NpuApp
{
    public static int Read(NpuBase<NpuSquare> b)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return b.V.Seven();
    }

    public static int Boom(NpuDerived<NpuSquare?> d)
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: V may be null.");
        NpuBase<NpuSquare> b = d!;
        return Read(b);
    }
}
