// #267: a sorted dictionary that came in may use any order. Under one that finds every two keys equal, setting key 2 replaces
// the value of key 1.
// @expect: rejected
// @witness: Corpus.Collections.ComparerSortedDictParam.Lookup(Corpus.Collections.ComparerSortedDictParamMake.OneKey())
using System.Collections.Generic;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Unverifiable]
public static class ComparerSortedDictParamMake
{
    public static ImmutableSortedDictionary<int, int> OneKey() => ImmutableSortedDictionary.Create<int, int>(Comparer<int>.Create((a, b) => 0));
}

[Verifiable]
public static class ComparerSortedDictParam
{
    public static int Lookup(ImmutableSortedDictionary<int, int> d)
    {
        Spec.Ensures<int>(r => r == 10, "Wrong: key 1 keeps its value, unless the order finds 1 and 2 equal.");
        return d.SetItem(1, 10).SetItem(2, 20)[1];
    }
}
