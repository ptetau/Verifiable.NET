// #268: a member declared where nullable annotations are off (`#nullable disable`) may give null whatever its type
// says, and C#'s analysis says nothing of it. Coll returned null for an ImmutableList<int>, and annotated code passed it
// on to Size, which was proved as if it is not null: Passed() throws NullReferenceException. Read directly, its Count, a
// Contains on it and a foreach over it were taken as not null where C#'s analysis said so, and each throws too.
// @expect: rejected
// @witness: Corpus.Calls.NobApp.Passed()
// @witness: Corpus.Calls.NobApp.Counted()
// @witness: Corpus.Calls.NobApp.Searched()
// @witness: Corpus.Calls.NobApp.Walked()
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Calls;

#nullable disable
[Verifiable]
public static class NobOld
{
    public static ImmutableList<int> Coll() => null;
}
#nullable enable

[Verifiable]
public static class NobApp
{
    public static int Size(ImmutableList<int> xs)
    {
        Spec.Ensures<int>(r => r >= 0, "A count.");
        return xs.Count;
    }

    public static int Passed()
    {
        Spec.Ensures<int>(r => r >= 0, "Wrong: Coll gives null.");
        return Size(NobOld.Coll());
    }

    public static int Counted()
    {
        Spec.Ensures<int>(r => r >= -1, "Wrong: Coll gives null.");
        return NobOld.Coll().Count;
    }

    public static bool Searched() => NobOld.Coll().Contains(1);

    public static int Walked()
    {
        Spec.Ensures<int>(r => r >= 0, "Wrong: Coll gives null.");
        var t = 0;
        foreach (var x in NobOld.Coll())
        {
            Spec.LoopInvariant(t >= 0 && t <= 1, "Zero or one.");
            t = x > 0 ? 1 : 0;
        }

        return t;
    }
}
