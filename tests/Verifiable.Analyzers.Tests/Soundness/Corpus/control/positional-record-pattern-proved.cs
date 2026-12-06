// A correct program: a positional pattern on a record calls its compiler-written Deconstruct, which gives each member
// named like a parameter, in the parameter order; a null record class matches no positional pattern.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Control;

public readonly record struct PtP(int X, int Y);

public sealed record Box(int W, int H);

public record Shape(int Sides, int Size);

public sealed record Square(int Size, int Sides) : Shape(Sides, Size);

[Verifiable]
public static class PositionalRecordPatternProved
{
    public static int Quadrant(int x, int y)
    {
        Spec.Ensures<int>(r => r == (x > 0 && y > 0 ? 1 : x < 0 && y > 0 ? 2 : x < 0 && y < 0 ? 3 : x > 0 && y < 0 ? 4 : 0), "The quadrant, 0 on an axis.");
        return new PtP(x, y) switch
        {
            ( > 0, > 0) => 1,
            ( < 0, > 0) => 2,
            ( < 0, < 0) => 3,
            ( > 0, < 0) => 4,
            _ => 0,
        };
    }

    public static bool Flat(int w, int h, bool none)
    {
        Spec.Ensures<bool>(r => r == (!none && h == 0), "A null box is not flat.");
        Box? b = none ? null : new Box(w, h);
        return b is (_, 0);
    }

    public static int FirstPart(int size, int sides)
    {
        // Square(Size, Sides) stores the base's Sides and Size first, but deconstructs as (Size, Sides).
        Spec.Ensures<int>(r => r == size, "The first part is Size.");
        return new Square(size, sides) is (var first, _) ? first : 0;
    }
}
