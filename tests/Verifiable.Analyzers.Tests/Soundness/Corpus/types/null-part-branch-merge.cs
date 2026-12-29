// #342: where branches meet, a variable's value took the type of the first branch's value. A Box<Square> set to a
// Box<Square?> holding null on one branch (`b = new Box<Square?>(null)!`) kept the type Box<Square> after the if, so the
// check that a value handed to Read has a square in its box saw nothing to check, while Read assumed one: Boom was
// proved, and Boom(true) throws NullReferenceException.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Types.NpbApp.Boom(true)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record NpbSquare(int Side)
{
    public int Seven() => 7;
}

[Verifiable]
public sealed record NpbBox<T>(T Value);

[Verifiable]
public static class NpbApp
{
    public static int Read(NpbBox<NpbSquare> b)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return b.Value.Seven();
    }

    public static int Boom(bool c)
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: on one branch the box holds null.");
        NpbBox<NpbSquare> b = new NpbBox<NpbSquare>(new NpbSquare(1));
        if (c)
        {
            b = new NpbBox<NpbSquare?>(null)!;
        }

        return Read(b);
    }
}
