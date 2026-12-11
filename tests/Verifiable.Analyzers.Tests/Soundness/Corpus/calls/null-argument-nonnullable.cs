// #268 (the review of #254, nn11): a method assumes a parameter of a non-nullable reference type is not null, but
// nothing made its callers prove it: a nullable local passed with only warning CS8604 was accepted. Seven's caller was
// proved to return 7 and throws NullReferenceException. Each argument for such a parameter is now a goal at the call,
// here for a method in the same assembly, an extension method's `this`, and a collection.
// @expect: rejected
// @witness: Corpus.Calls.NnaApp.Seven(0)
// @witness: Corpus.Calls.NnaApp.ExtensionSeven(0)
// @witness: Corpus.Calls.NnaApp.Count(0)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public sealed record NnaSquare(int Size)
{
    public int Seven() => 7;
}

[Verifiable]
public static class NnaLib
{
    public static int Seven(NnaSquare s)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return s.Seven();
    }

    public static int SevenOf(this NnaSquare s)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return s.Seven();
    }

    public static int Size(ImmutableList<int> items)
    {
        Spec.Ensures<int>(r => r >= 0, "A count is never negative.");
        return items.Count;
    }
}

[Verifiable]
public static class NnaApp
{
    public static int Seven(int s)
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: q is null for s <= 0.");
        NnaSquare? q = s > 0 ? new NnaSquare(s) : null;
        return NnaLib.Seven(q);
    }

    public static int ExtensionSeven(int s)
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: q is null for s <= 0.");
        NnaSquare? q = s > 0 ? new NnaSquare(s) : null;
        return q.SevenOf();
    }

    public static int Count(int s)
    {
        Spec.Ensures<int>(r => r >= 0, "Wrong: items is null for s <= 0.");
        ImmutableList<int>? items = s > 0 ? ImmutableList<int>.Empty.Add(s) : null;
        return NnaLib.Size(items);
    }
}
