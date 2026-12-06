// #249: `base.X` reads the base type's X: for an overridden auto-property, its own backing field, which an initializer
// of the derived record never sets; for a hidden one, the base's. The model kept one field per name.
// @expect: rejected
// @witness: Corpus.Types.HiddenBaseAccess.Overridden()
// @witness: Corpus.Types.HiddenBaseAccess.Hidden()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record HbaOB
{
    public virtual int X { get; init; }
}

[Verifiable]
public sealed record HbaOD : HbaOB
{
    public override int X { get; init; }
    public int BaseX() => base.X;
}

[Verifiable]
public record HbaNB
{
    public int X { get; init; }
}

[Verifiable]
public sealed record HbaND : HbaNB
{
    public new int X { get; init; }
    public int BaseX() => base.X;
}

[Verifiable]
public static class HiddenBaseAccess
{
    public static bool Overridden()
    {
        Spec.Ensures<bool>(r => r, "Wrong: the initializer runs the override's init; HbaOB's backing field stays 0.");
        return new HbaOD { X = 5 }.BaseX() == 5;
    }

    public static bool Hidden()
    {
        Spec.Ensures<bool>(r => r, "Wrong: the initializer sets HbaND.X; HbaNB.X stays 0.");
        return new HbaND { X = 5 }.BaseX() == 5;
    }
}
