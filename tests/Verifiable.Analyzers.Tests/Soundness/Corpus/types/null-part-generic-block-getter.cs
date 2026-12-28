// #347: a member of a generic type read on a value took the type arguments of the receiver's static type. A
// GBox<Box<Square?>> stored in a GBox<Box<Square>> gave a Box<Square> from a block-bodied property (`g.GetB`), so the
// check that the value handed to Read has a square in its box saw nothing to check, while Read assumed one. Boom was
// proved, and throws NullReferenceException.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Types.NgbApp.Boom()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record NgbSquare(int Side)
{
    public int Seven() => 7;
}

[Verifiable]
public sealed record NgbBox<T>(T Value);

[Verifiable]
public sealed record NgbGBox<T>(T Value)
{
    public T GetB
    {
        get
        {
            return Value;
        }
    }
}

[Verifiable]
public static class NgbApp
{
    public static int Read(NgbBox<NgbSquare> b)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return b.Value.Seven();
    }

    public static int Boom()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the box holds null.");
        NgbGBox<NgbBox<NgbSquare>> g = new NgbGBox<NgbBox<NgbSquare?>>(new NgbBox<NgbSquare?>(null))!;
        return Read(g.GetB);
    }
}
