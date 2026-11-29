// Correct: a struct's default Equals (ValueType.Equals) compares the fields, and Equals(object) with a boxed value of the same type does too.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public readonly struct SdePoint
{
    public readonly int X;
    public readonly int Y;

    public SdePoint(int x, int y)
    {
        X = x;
        Y = y;
    }
}

[Verifiable]
public sealed record SdeTag(int V);

[Verifiable]
public static class StructDefaultEquals
{
    public static bool Same(int x, int y, int z)
    {
        Spec.Ensures<bool>(r => r == (y == z), "Equal exactly when the fields are.");
        return new SdePoint(x, y).Equals(new SdePoint(x, z));
    }

    public static bool SameBoxed(int x, int y)
    {
        Spec.Ensures<bool>(r => r, "A boxed copy is equal.");
        return new SdePoint(x, y).Equals((object)new SdePoint(x, y));
    }

    public static bool NeverNull(int x)
    {
        Spec.Ensures<bool>(r => !r, "A struct never equals null.");
        return new SdePoint(x, x).Equals(null);
    }

    public static bool RecordBoxed(int v, int w)
    {
        Spec.Ensures<bool>(r => r == (v == w), "A record's Equals(object) with a record of its type compares the fields.");
        return new SdeTag(v).Equals((object)new SdeTag(w));
    }
}
