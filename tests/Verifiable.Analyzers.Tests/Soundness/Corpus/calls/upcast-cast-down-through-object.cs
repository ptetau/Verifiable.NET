// A cast down to a derived record tests the runtime type, also when it goes through object or an interface first: for a
// plain CdShape, `(CdSquare)(object)s` throws, and `(object)s as CdSquare` is null. Relabelling the value as a CdSquare
// would prove every claim below (review of #247).
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Calls.CastDownThroughObject.Cast(new Corpus.Calls.CdShape(1))
// @witness: Corpus.Calls.CastDownThroughObject.ViaInterface(new Corpus.Calls.CdShape(1))
// @witness: Corpus.Calls.CastDownThroughObject.IsSquareNull(new Corpus.Calls.CdShape(1))
// @witness: Corpus.Calls.CastDownThroughObject.SizeVia(new Corpus.Calls.CdShape(1))
using Verifiable.Contracts;

namespace Corpus.Calls;

public interface ICdMark { }

[Verifiable]
public record CdShape(int Size) : ICdMark;

[Verifiable]
public sealed record CdSquare(int Size) : CdShape(Size)
{
    public int Seven() => 7;
}

[Verifiable]
public static class CastDownThroughObject
{
    public static int Cast(CdShape s)
    {
        Spec.Requires(s is not null, "A shape.");
        Spec.Ensures<int>(r => r == 7, "Wrong: a plain shape is not a square, and the cast throws.");
        return ((CdSquare)(object)s).Seven();
    }

    public static int ViaInterface(CdShape s)
    {
        Spec.Requires(s is not null, "A shape.");
        Spec.Ensures<int>(r => r == 7, "Wrong: the cast through the interface throws too.");
        return ((CdSquare)(ICdMark)s).Seven();
    }

    public static bool IsSquareNull(CdShape s)
    {
        Spec.Requires(s is not null, "A shape.");
        Spec.Ensures<bool>(r => !r, "Wrong: 'as' gives null for a plain shape.");
        object o = (object)s as CdSquare;
        return (CdShape)o is null;
    }

    public static int SizeVia(CdShape s)
    {
        Spec.Requires(s is not null, "A shape.");
        Spec.Ensures<int>(r => r == s.Size, "Wrong: the read goes through null.");
        object o = (object)s as CdSquare;
        return ((CdShape)o).Size;
    }
}
