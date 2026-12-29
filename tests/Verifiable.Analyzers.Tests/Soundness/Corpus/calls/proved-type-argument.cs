// #268: the controls for nullable type arguments and patterns. A non-nullable type argument for a constrained type
// parameter is accepted; a value of it converted to its constraint is not null; a type parameter that allows null is
// tested for null before use; an unconstrained one takes any type argument; and a pattern that tests a nullable list or
// property for null proves it is not null. What a verified method declared to return a non-nullable T returns, an element
// of a list of T, and a field of a record of T are not null; an [AllowNull] parameter tested for null may be given null.
// @expect: proved
// @open-types: set aside
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public record PtaShape(int Size)
{
    public int Seven() => 7;
}

[Verifiable]
public sealed record PtaShelf(ImmutableList<int>? Items);

[Verifiable]
public sealed record PtaBox<T>(T Value) where T : PtaShape;

[Verifiable]
public static class PtaApp
{
    public static int Seven(PtaShape s)
    {
        Spec.Ensures<int>(r => r == 7, "Every shape has seven.");
        return s.Seven();
    }

    public static int Size(ImmutableList<int> xs)
    {
        Spec.Ensures<int>(r => r >= 0, "A count.");
        return xs.Count;
    }

    public static int Converted<T>(T x) where T : PtaShape
    {
        Spec.Ensures<int>(r => r == 7, "A T is not null.");
        PtaShape s = x;
        return Seven(s);
    }

    public static int UpcastRead<T>(T x) where T : PtaShape
    {
        Spec.Ensures<int>(r => r >= 0, "A T converted to its constraint is not null.");
        PtaShape s = x;
        return s.Size >= 0 ? 1 : 0;
    }

    public static T Same<T>(T x) where T : PtaShape
    {
        if (x.Size > 100)
        {
            return x;
        }

        return x;
    }

    public static int Returned<T>(T x) where T : PtaShape
    {
        Spec.Ensures<int>(r => r == 7, "A verified method's T is not null.");
        return Same(x).Seven();
    }

    public static int Element<T>(ImmutableList<T> xs) where T : PtaShape
    {
        Spec.Ensures<int>(r => r == 7, "An element of a list of T is not null.");
        return xs.Count > 0 ? xs[0].Seven() : 7;
    }

    public static int Field<T>(PtaBox<T> b) where T : PtaShape
    {
        Spec.Ensures<int>(r => r == 7, "A field of a record of T is not null.");
        return b.Value.Seven();
    }

    public static int AllowedTested<T>([AllowNull] T x) where T : PtaShape
    {
        Spec.Ensures<int>(r => r == 7 || r == 0, "Tested for null.");
        return x is null ? 0 : x.Seven();
    }

    public static int GivenNullAllowed()
    {
        Spec.Ensures<int>(r => r == 0, "An [AllowNull] parameter may be given null.");
        return AllowedTested<PtaShape>(null);
    }

    public static int Tested<T>(T x) where T : PtaShape?
    {
        Spec.Ensures<int>(r => r == 7 || r == 0, "Tested for null.");
        return x is null ? 0 : Seven(x);
    }

    public static int Count<T>(ImmutableList<T> xs)
    {
        Spec.Ensures<int>(r => r >= 0, "A count.");
        return xs.Count;
    }

    public static int Given()
    {
        Spec.Ensures<int>(r => r == 7, "A shape that is not null.");
        return Converted(new PtaShape(1));
    }

    public static int GivenNull()
    {
        Spec.Ensures<int>(r => r == 0, "Tested for null.");
        return Tested<PtaShape?>(null);
    }

    public static int CountedNulls()
    {
        Spec.Ensures<int>(r => r >= 0, "A count of items that may be null.");
        ImmutableList<PtaShape?> xs = [null];
        return Count(xs);
    }

    public static int Bound(PtaShelf s)
    {
        Spec.Ensures<int>(r => r >= 0, "Tested for null.");
        return s.Items is { } m ? Size(m) : 0;
    }

    public static int NonEmpty(ImmutableList<int>? m)
    {
        Spec.Ensures<int>(r => r >= 0, "Tested for null.");
        return m is { Count: > 0 } ? Size(m) : 0;
    }
}
