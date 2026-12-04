// The indexer of an ImmutableSortedDictionary throws KeyNotFoundException for a key that is not there.
// @expect: rejected
// @witness: Corpus.Collections.SortedDictionaryMissingKey.Read(2)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SortedDictionaryMissingKey
{
    public static int Read(int k)
    {
        Spec.Ensures<int>(r => r == 10, "Wrong: every key maps to 10.");
        return ImmutableSortedDictionary<int, int>.Empty.Add(1, 10)[k];
    }
}
