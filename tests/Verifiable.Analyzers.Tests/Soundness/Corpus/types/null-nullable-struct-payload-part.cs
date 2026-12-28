// #319: a NnsBox<NnsSquare?>? (a Nullable<T> of a struct whose part may be null) was handed on as a NnsBox<NnsSquare>?.
// Read is proved as if the payload's part is not null when there is a payload, and no goal was set for the payload of a
// Nullable<T>, so Boom was proved: it throws NullReferenceException.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Types.NnsApp.Boom()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record NnsSquare(int Side)
{
    public int Seven() => 7;
}

[Verifiable]
public readonly record struct NnsBox<T>(T Value);

[Verifiable]
public static class NnsApp
{
    public static int Read(NnsBox<NnsSquare>? b)
    {
        Spec.Ensures<int>(r => r == 7 || r == 0, "Seven, or nothing.");
        return b.HasValue ? b.Value.Value.Seven() : 0;
    }

    public static int Boom()
    {
        Spec.Ensures<int>(r => r == 7 || r == 0, "Wrong: the payload's square is null.");
        NnsBox<NnsSquare?>? b = new NnsBox<NnsSquare?>(null);
        return Read(b!);
    }
}
