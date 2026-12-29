// #268: a null made in generic code reaches a type that says it is not null once the type parameter is a non-nullable
// reference type. Get<T> gave `default!` as a T, and Empty<T> stored it in a Box<T>: each was proved, and each call
// below throws NullReferenceException.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Calls.NgdApp.Size(Corpus.Calls.NgdApp.Get<System.Collections.Immutable.ImmutableList<int>>())
// @witness: Corpus.Calls.NgdApp.Boxed()
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public sealed record NgdSquare(int Size)
{
    public int Seven() => 7;
}

[Verifiable]
public sealed record NgdBox<T>(T Value);

[Verifiable]
public static class NgdApp
{
    public static int Size(ImmutableList<int> xs)
    {
        Spec.Ensures<int>(r => r >= 0, "A count.");
        return xs.Count;
    }

    public static T Get<T>() => default!;

    public static NgdBox<T> Empty<T>() => new NgdBox<T>(default!);

    public static int Boxed()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the boxed square is null.");
        return Empty<NgdSquare>().Value.Seven();
    }
}
