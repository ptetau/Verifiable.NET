// #249 C: in AreaOf<TT> where TT : HgShape, `x.Area` binds HgShape.Area, the constraint's member. Expanded for TT = HgSquare,
// the analyzer looked Area up by name on HgSquare and read its hiding Area = 0. At run time AreaOf(new HgSquare(1)) is 1.
// @expect: rejected
// @witness: Corpus.Types.HiddenGeneric.Gen()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record HgShape(int Size)
{
    public int Area => Size;
}

[Verifiable]
public sealed record HgSquare(int Size) : HgShape(Size)
{
    public new int Area => 0;
}

[Verifiable]
public static class HiddenGeneric
{
    private static int AreaOf<TT>(TT x) where TT : HgShape => x.Area;

    public static bool Gen()
    {
        Spec.Ensures<bool>(r => r, "Wrong: AreaOf reads HgShape.Area, which is Size = 1.");
        return AreaOf(new HgSquare(1)) == 0;
    }
}
