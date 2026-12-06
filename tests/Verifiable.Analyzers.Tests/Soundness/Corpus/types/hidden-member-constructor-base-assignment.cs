// #251 review: `base.X = v` in a constructor calls the base type's setter without virtual dispatch, so it stores into
// the base's backing field, not the override's. The model dispatched the store to the override's slot: `new D(5).X == 5`
// and `new D(5).BaseX() == 0` were both proved, and both are false.
// @expect: rejected
// @witness: Corpus.Types.HcbaUse.Derived()
// @witness: Corpus.Types.HcbaUse.Base()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record HcbaB
{
    public virtual int X { get; init; }
}

[Verifiable]
public sealed record HcbaD : HcbaB
{
    public override int X { get; init; }
    public HcbaD(int v) { base.X = v; }
    public int BaseX() => base.X;
}

[Verifiable]
public static class HcbaUse
{
    public static bool Derived()
    {
        Spec.Ensures<bool>(r => r, "base.X = v leaves the override's X at 0");
        return new HcbaD(5).X == 5;
    }

    public static bool Base()
    {
        Spec.Ensures<bool>(r => r, "base.X = v sets the base's X");
        return new HcbaD(5).BaseX() == 0;
    }
}
