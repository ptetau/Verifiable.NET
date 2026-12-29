// #347: a member of a generic type read on a value took the type arguments of the receiver's static type. A
// GBox<Box<Square?>> stored in a GBox<Box<Square>> gave a Box<Square> from an expression-bodied property (`g.Get`), so
// the check that the value handed to Read has a square in its box saw nothing to check, while Read assumed one. Boom
// was proved, and throws NullReferenceException.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Types.NgpApp.Boom()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record NgpSquare(int Side)
{
    public int Seven() => 7;
}

[Verifiable]
public sealed record NgpBox<T>(T Value);

[Verifiable]
public sealed record NgpGBox<T>(T Value)
{
    public T Get => Value;
}

[Verifiable]
public static class NgpApp
{
    public static int Read(NgpBox<NgpSquare> b)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return b.Value.Seven();
    }

    public static int Boom()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the box holds null.");
        NgpGBox<NgpBox<NgpSquare>> g = new NgpGBox<NgpBox<NgpSquare?>>(new NgpBox<NgpSquare?>(null))!;
        return Read(g.Get);
    }
}
