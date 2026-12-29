// #268: a Box<NnnSquare?> used as a Box<NnnSquare>, or an ImmutableList<NnnSquare?> as an ImmutableList<NnnSquare>,
// is the same object (C# only warns, CS8620, and `!` silences it), but a method that takes the second type assumes the
// part it says is not null is not. BoxSeven and First were proved to read it: each throws NullReferenceException.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Calls.NnnApp.Boxed(0)
// @witness: Corpus.Calls.NnnApp.Listed(0)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public sealed record NnnSquare(int Size)
{
    public int Seven() => 7;
}

[Verifiable]
public sealed record NnnBox<T>(T Value);

[Verifiable]
public static class NnnApp
{
    public static int BoxSeven(NnnBox<NnnSquare> b)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return b.Value.Seven();
    }

    public static int First(ImmutableList<NnnSquare> items)
    {
        Spec.Requires(items.Count > 0, "Not empty.");
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return items[0].Seven();
    }

    public static int Boxed(int s)
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the box holds null for s <= 0.");
        var b = new NnnBox<NnnSquare?>(s > 0 ? new NnnSquare(s) : null);
        return BoxSeven(b!);
    }

    public static int Listed(int s)
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the list holds null for s <= 0.");
        var items = ImmutableList<NnnSquare?>.Empty.Add(s > 0 ? new NnnSquare(s) : null);
        return First(items!);
    }
}
