// #251 review (already on main): the compiler's Deconstruct of `D(int X, int Y)` reads D.X, a computed property that
// hides the stored B.X. A positional pattern and a deconstruction read the stored slot named X instead, so
// `a == d.BX()` was proved; at run time `a` is 9 and `d.BX()` is 5. Reading a member that is not stored is now refused.
// @expect: rejected
// @witness: Corpus.Types.HdcUse.Pat(new Corpus.Types.HdcD(5, 6))
// @witness: Corpus.Types.HdcUse.Dec(new Corpus.Types.HdcD(5, 6))
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record HdcB(int X, int Y)
{
    public int BX() => X;
}

[Verifiable]
public sealed record HdcD(int X, int Y) : HdcB(X, Y)
{
    public new int X => 9;
}

[Verifiable]
public static class HdcUse
{
    public static bool Pat(HdcD d)
    {
        Spec.Requires(d != null, "d");
        Spec.Ensures<bool>(r => r, "the pattern's X is B's X");
        return d is HdcD(var a, _) && a == d.BX();
    }

    public static bool Dec(HdcD d)
    {
        Spec.Requires(d != null, "d");
        Spec.Ensures<bool>(r => r, "the deconstructed X is B's X");
        var (a, _) = d;
        return a == d.BX();
    }
}
