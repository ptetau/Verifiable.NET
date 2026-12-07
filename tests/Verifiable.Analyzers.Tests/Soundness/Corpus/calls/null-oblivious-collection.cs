// #268: a member declared where nullable annotations are off (`#nullable disable`) may give null whatever its type
// says, and C#'s analysis says nothing of it. Coll returned null for an ImmutableList<int>, and annotated code passed it
// on to Size, which was proved as if it is not null: Passed() throws NullReferenceException.
// @expect: rejected
// @witness: Corpus.Calls.NobApp.Passed()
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
}
