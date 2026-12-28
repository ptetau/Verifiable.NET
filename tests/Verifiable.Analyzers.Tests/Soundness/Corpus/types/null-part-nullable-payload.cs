// #347: the payload of a Nullable<T> took the type of the first construction of T the model met. Every construction
// of a struct shares one sort whatever its annotations, so `n.Value` of an SBox<Square>? holding an SBox<Square?> was
// an SBox<Square>, and the check that the value handed to Read has a square in it saw nothing to check, while Read
// assumed one. Boom was proved, and throws NullReferenceException.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Types.NnpApp.Boom()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record NnpSquare(int Side)
{
    public int Seven() => 7;
}

[Verifiable]
public readonly record struct NnpSBox<T>(T Value);

[Verifiable]
public static class NnpApp
{
    public static int Read(NnpSBox<NnpSquare> b)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return b.Value.Seven();
    }

    public static int Boom()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the box holds null.");
        NnpSBox<NnpSquare> s = new NnpSBox<NnpSquare?>(null)!;
        NnpSBox<NnpSquare>? n = s;
        return Read(n.Value);
    }
}
