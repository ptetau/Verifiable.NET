// A correct program: generic helpers are expanded for the type arguments of each call (#203), so what they return is
// known exactly, for an int, a string and an ImmutableArray alike.
// @expect: proved
// @open-types: set aside
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Calls;

public readonly record struct Span2<T>(T Lo, T Hi);

[Verifiable]
public static class GenericHelperProved
{
    public static T Id<T>(T a) => a;

    public static T Pick<T>(T a, T b, bool first) => first ? Id(a) : b;

    public static Span2<T> Make<T>(T lo, T hi) => new Span2<T>(lo, hi);

    public static int Count<T>(ImmutableArray<T> xs)
    {
        Spec.Requires(!xs.IsDefault, "A real array.");
        Spec.Ensures<int>(r => r == xs.Length, "Its length.");
        return xs.Length;
    }

    public static int First(int a, int b)
    {
        Spec.Ensures<int>(r => r == a, "The first one.");
        return Pick(a, b, true);
    }

    public static string Second(string a, string b)
    {
        Spec.Ensures<string>(r => r == b, "The second one.");
        return Pick(a, b, false);
    }

    public static int High(int lo, int hi)
    {
        Spec.Ensures<int>(r => r == hi, "The high end.");
        return Make(lo, hi).Hi;
    }

    public static int Two(int x)
    {
        Spec.Ensures<int>(r => r == 2, "Two items.");
        return Count(ImmutableArray.Create(x, x));
    }
}
