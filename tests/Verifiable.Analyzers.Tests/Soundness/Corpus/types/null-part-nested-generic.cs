// #342: a generic type nested in a class (NpnOuter.NBox<T>) was not followed when a value was stored in a variable of
// that type with other annotations: the variable took its declared type NBox<Square>, so the check that a value handed
// to Read has a square in its box saw nothing to check, while Read assumed one. Boom was proved, and throws
// NullReferenceException.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Types.NpnApp.Boom()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record NpnSquare(int Side)
{
    public int Seven() => 7;
}

[Verifiable]
public static class NpnOuter
{
    public sealed record NBox<T>(T Value);
}

[Verifiable]
public static class NpnApp
{
    public static int Read(NpnOuter.NBox<NpnSquare> b)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return b.Value.Seven();
    }

    public static int Boom()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the box holds null.");
        NpnOuter.NBox<NpnSquare> b = new NpnOuter.NBox<NpnSquare?>(null)!;
        return Read(b);
    }
}
