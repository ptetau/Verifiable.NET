// #342: a variable a loop carries round was given its declared type at the loop's head. A Box<Square> set in the loop
// to a Box<Square?> holding null (`b = new Box<Square?>(null)!`) was a Box<Square> after the loop, so the check that a
// value handed to Read has a square in its box saw nothing to check, while Read assumed one: Boom was proved, and
// Boom(1) throws NullReferenceException.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Types.NplApp.Boom(1)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record NplSquare(int Side)
{
    public int Seven() => 7;
}

[Verifiable]
public sealed record NplBox<T>(T Value);

[Verifiable]
public static class NplApp
{
    public static int Read(NplBox<NplSquare> b)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return b.Value.Seven();
    }

    public static int Boom(int n)
    {
        Spec.Requires(n >= 0, "A count.");
        Spec.Ensures<int>(r => r == 7, "Wrong: after one pass the box holds null.");
        NplBox<NplSquare> b = new NplBox<NplSquare>(new NplSquare(1));
        var k = n;
        while (k > 0)
        {
            Spec.Decreases(k, "k counts down.");
            b = new NplBox<NplSquare?>(null)!;
            k--;
        }

        return Read(b);
    }
}
