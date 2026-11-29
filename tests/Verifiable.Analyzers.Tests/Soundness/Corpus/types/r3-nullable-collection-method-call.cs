// A method called on an ImmutableList (or ImmutableDictionary, ImmutableHashSet) whose parameter is annotated `?` throws
// NullReferenceException when it is null. The analyzer checked a property read on such a receiver but not these method calls.
// @expect: rejected
// @witness: Corpus.Types.R3NullableCollectionCall.Append(null)
// @witness: Corpus.Types.R3NullableCollectionCall.Has(null)
// @witness: Corpus.Types.R3NullableCollectionCall.Contains(null)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class R3NullableCollectionCall
{
    public static int Append(ImmutableList<int>? items)
    {
        Spec.Ensures<int>(r => r >= 0, "A count.");
        return items!.Add(1).Count;
    }

    public static bool Has(ImmutableDictionary<int, int>? map)
    {
        Spec.Ensures<bool>(r => r || !r, "A bool.");
        return map!.ContainsKey(1);
    }

    public static bool Contains(ImmutableHashSet<int>? set)
    {
        Spec.Ensures<bool>(r => r || !r, "A bool.");
        return set!.Contains(1);
    }
}
