// #268: a member declared where nullable annotations are off (`#nullable disable`) gives an ImmutableList<OeSquare>
// whose OeSquare says nothing of null, a box whose field may be null and a tuple whose element may be. C# still calls an
// element, a field or a tuple element read from them not null, and annotated code took each as not null: as an element,
// in a local of the annotated type, after First, as a field and as a tuple element, and was proved (ng53, ng54). A
// not-null rule comes from a type only where its annotation at that position says not null. Each call below throws
// NullReferenceException.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Calls.OeApp.Element()
// @witness: Corpus.Calls.OeApp.TypedLocal()
// @witness: Corpus.Calls.OeApp.FirstItem()
// @witness: Corpus.Calls.OeApp.Field()
// @witness: Corpus.Calls.OeApp.TupleItem()
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public sealed record OeSquare(int Size)
{
    public int Seven() => 7;
}

[Verifiable]
public sealed record OeBox<T>(T Value);

#nullable disable
[Verifiable]
public static class OeOld
{
    public static ImmutableList<OeSquare> List(int n)
    {
        Spec.Requires(n >= 0 && n < 10, "A short list.");
        Spec.Ensures<ImmutableList<OeSquare>>(r => r is not null && r.Count == n + 1, "A null, then n squares.");
        var acc = ImmutableList<OeSquare>.Empty.Add(null);
        for (int i = 0; i < n; i++)
        {
            Spec.LoopInvariant(acc is not null && i >= 0 && i <= n && acc.Count == i + 1, "One more each pass.");
            Spec.Decreases(n - i, "i rises to n.");
            acc = acc.Add(new OeSquare(i));
        }

        return acc;
    }

    public static OeBox<OeSquare> MakeBox()
    {
        Spec.Ensures<OeBox<OeSquare>>(r => r is not null, "A box.");
        return new OeBox<OeSquare>(null);
    }

    public static (OeSquare, int) Pair() => (null, 1);
}
#nullable enable

[Verifiable]
public static class OeApp
{
    public static int Element()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the first item is null.");
        var l = OeOld.List(2);
        return l[0].Seven();
    }

    public static int TypedLocal()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the first item is null.");
        ImmutableList<OeSquare> l = OeOld.List(2);
        return l[0].Seven();
    }

    public static int FirstItem()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the first item is null.");
        return OeOld.List(2).First().Seven();
    }

    public static int Field()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the box holds null.");
        return OeOld.MakeBox().Value.Seven();
    }

    public static int TupleItem()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the pair holds null.");
        return OeOld.Pair().Item1.Seven();
    }
}
