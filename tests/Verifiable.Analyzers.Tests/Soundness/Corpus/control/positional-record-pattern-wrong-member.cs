// A positional pattern reads the members in the order of the record's parameters, never the order its fields are
// stored in: Square(Size, Sides) stores Sides first, yet its first part is Size.
// @expect: rejected
// @witness: Corpus.Control.PositionalRecordPatternWrongMember.FirstPart(4, 3)
using Verifiable.Contracts;

namespace Corpus.Control;

public record ShapeW(int Sides, int Size);

public sealed record SquareW(int Size, int Sides) : ShapeW(Sides, Size);

[Verifiable]
public static class PositionalRecordPatternWrongMember
{
    public static int FirstPart(int size, int sides)
    {
        Spec.Ensures<int>(r => r == sides, "Wrong: the first part is Size.");
        return new SquareW(size, sides) is (var first, _) ? first : 0;
    }
}
