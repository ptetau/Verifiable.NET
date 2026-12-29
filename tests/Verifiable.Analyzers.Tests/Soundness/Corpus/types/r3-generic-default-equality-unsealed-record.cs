// The Equals of an unsealed record also compares the runtime type: a Shape is not equal to a Square with the same side.
// A generic comparison may not be given a type argument whose equality the model does not hold (#228).
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Types.GenericDefaultEqualityUnsealedRecord.BySide(new Corpus.Types.Shape(2), new Corpus.Types.Square(2, "sq"))
using System.Collections.Generic;
using Verifiable.Contracts;

namespace Corpus.Types;

public record Shape(int Side);

public sealed record Square(int Side, string Name) : Shape(Side);

[Verifiable]
public static class GenericDefaultEqualityUnsealedRecord
{
    internal static bool Same<T>(T a, T b) => EqualityComparer<T>.Default.Equals(a, b);

    public static bool BySide(Shape a, Shape b)
    {
        Spec.Requires(a != null && b != null, "Both present.");
        Spec.Ensures<bool>(r => r == (a.Side == b.Side), "Wrong: a Square is not equal to a Shape.");
        return Same(a, b);
    }
}
