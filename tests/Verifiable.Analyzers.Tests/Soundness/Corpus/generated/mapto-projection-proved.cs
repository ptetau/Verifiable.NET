// #332: a [MapTo] projection is proved like hand-written code, and a correct one still proves: the target's
// constructor has no precondition, and the caller's postcondition follows from the projection.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Generated;

[Verifiable]
public sealed record Point(int X, int Y);

[Verifiable]
[MapTo(typeof(Point))]
public sealed record PointDto(int X, int Y);

[Verifiable]
public static class MapToProved
{
    public static int SumOf(int x, int y)
    {
        Spec.Requires(x >= -1000 && x <= 1000 && y >= -1000 && y <= 1000, "small");
        Spec.Ensures<int>(r => r == x + y, "the projection copies both coordinates");
        var p = new PointDto(x, y).ToPoint();
        return p.X + p.Y;
    }
}
