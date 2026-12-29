// #347: a member of a generic type read on a value took the type arguments of the receiver's static type. A
// GBox<Box<Square?>> stored in a GBox<Box<Square>> gave a Box<Square> from an expression-bodied method (`g.GetM()`), so
// the check that the value handed to Read has a square in its box saw nothing to check, while Read assumed one. Boom
// was proved, and throws NullReferenceException.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Types.NgmApp.Boom()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record NgmSquare(int Side)
{
    public int Seven() => 7;
}

[Verifiable]
public sealed record NgmBox<T>(T Value);

[Verifiable]
public sealed record NgmGBox<T>(T Value)
{
    public T GetM() => Value;
}

[Verifiable]
public static class NgmApp
{
    public static int Read(NgmBox<NgmSquare> b)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return b.Value.Seven();
    }

    public static int Boom()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the box holds null.");
        NgmGBox<NgmBox<NgmSquare>> g = new NgmGBox<NgmBox<NgmSquare?>>(new NgmBox<NgmSquare?>(null))!;
        return Read(g.GetM());
    }
}
