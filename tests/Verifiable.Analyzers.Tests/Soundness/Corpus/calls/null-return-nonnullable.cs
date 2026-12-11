// #250 (the review of #254, z01, s03): a caller assumes a method whose return type is not nullable returns a value that
// is not null, but nothing made the method prove it: `null!`, or a nullable local returned with only a warning, passed.
// Seven was proved and throws NullReferenceException. Returning a value that is not null is now a goal of every method
// whose return type (or out parameter) says so.
// @expect: rejected
// The same for a collection, whose null the model has no case for: Count was proved and throws.
// @witness: Corpus.Calls.NrnApp.Seven(0)
// @witness: Corpus.Calls.NrnApp.Count(0)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public sealed record NrnSquare(int Size)
{
    public int Seven() => 7;
}

[Verifiable]
public static class NrnApp
{
    // A block body, so that the runtime check sees a run enter Pick, which is refused now.
    public static NrnSquare Pick(int s)
    {
        return s > 0 ? new NrnSquare(s) : null!;
    }

    public static ImmutableList<int> Items(int s)
    {
        return s > 0 ? ImmutableList<int>.Empty.Add(s) : null!;
    }

    public static int Count(int s)
    {
        Spec.Ensures<int>(r => r >= 0, "Wrong: Items returns null for s <= 0.");
        return Items(s).Count;
    }

    public static int Seven(int s)
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: Pick returns null for s <= 0.");
        return Pick(s).Seven();
    }
}
