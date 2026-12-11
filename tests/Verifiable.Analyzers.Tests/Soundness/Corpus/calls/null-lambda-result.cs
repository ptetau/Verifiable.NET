// #268: what a lambda returns where its delegate's return type says not null was checked only where the code looked
// like it could give null, and `(LrSquare)null!`, `default(LrSquare)!`, a conditional with one, and a `default(T)!` did
// not (ng55, ng56). The list Select builds then held a null that annotated code read as not null, and was proved. Each
// call below throws NullReferenceException (the generic method through a non-generic caller that gives LrShape).
// @expect: rejected
// @witness: Corpus.Calls.LrApp.CastNull(System.Collections.Immutable.ImmutableList.Create(1))
// @witness: Corpus.Calls.LrApp.DefaultNull(System.Collections.Immutable.ImmutableList.Create(1))
// @witness: Corpus.Calls.LrApp.Conditional(System.Collections.Immutable.ImmutableList.Create(1))
// @witness: Corpus.Calls.LrApp.DefaultShape(System.Collections.Immutable.ImmutableList.Create(1))
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public sealed record LrSquare(int Size)
{
    public int Seven() => 7;
}

[Verifiable]
public record LrShape(int Size)
{
    public int Seven() => 7;
}

[Verifiable]
public static class LrApp
{
    public static int CastNull(ImmutableList<int> xs)
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the lambda gives null.");
        var ts = xs.Select(i => (LrSquare)null!).ToImmutableList();
        return ts.Count > 0 ? ts[0].Seven() : 7;
    }

    public static int DefaultNull(ImmutableList<int> xs)
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the lambda gives null.");
        var ts = xs.Select(i => default(LrSquare)!).ToImmutableList();
        return ts.Count > 0 ? ts[0].Seven() : 7;
    }

    public static int Conditional(ImmutableList<int> xs)
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the lambda gives null for a positive item.");
        var ts = xs.Select(i => i > 0 ? default(LrSquare)! : new LrSquare(1)).ToImmutableList();
        return ts.Count > 0 ? ts[0].Seven() : 7;
    }

    public static int First<T>(ImmutableList<T> ts) where T : LrShape
    {
        Spec.Ensures<int>(r => r == 7, "Every shape has seven.");
        return ts.Count > 0 ? ts[0].Seven() : 7;
    }

    public static int Default<T>(ImmutableList<int> xs) where T : LrShape
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the lambda gives null.");
        return First(xs.Select(i => default(T)!).ToImmutableList());
    }

    public static int DefaultShape(ImmutableList<int> xs)
    {
        Spec.Ensures<int>(r => r == 7, "As Default promises.");
        return Default<LrShape>(xs);
    }
}
