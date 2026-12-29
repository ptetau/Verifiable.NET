// #319: the check that the parts of a value handed on are not null where the target type says so stopped, without a
// word, past three levels: a NpfBox<NpfBox<NpfBox<NpfBox<NpfBox<NpfSquare?>>>>> holding a null square was handed on as
// a NpfBox<NpfBox<NpfBox<NpfBox<NpfBox<NpfSquare>>>>>, and Boom was proved: it throws NullReferenceException.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Types.NpfApp.Boom()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record NpfSquare(int Side)
{
    public int Seven() => 7;
}

[Verifiable]
public sealed record NpfBox<T>(T Value);

[Verifiable]
public static class NpfApp
{
    public static int Read(NpfBox<NpfBox<NpfBox<NpfBox<NpfBox<NpfSquare>>>>> b)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return b.Value.Value.Value.Value.Value.Seven();
    }

    public static int Boom()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the innermost square is null.");
        var b = new NpfBox<NpfBox<NpfBox<NpfBox<NpfBox<NpfSquare?>>>>>(
            new NpfBox<NpfBox<NpfBox<NpfBox<NpfSquare?>>>>(
                new NpfBox<NpfBox<NpfBox<NpfSquare?>>>(
                    new NpfBox<NpfBox<NpfSquare?>>(
                        new NpfBox<NpfSquare?>(null)))));
        return Read(b!);
    }
}
