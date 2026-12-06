// #267: a dictionary that came in may use any key comparer. Under one that compares by parity, keys 1 and 3 are one key, so
// setting 3 replaces the value of 1.
// @expect: rejected
// @witness: Corpus.Collections.ComparerDictParam.DictCmp(Corpus.Collections.ComparerDictParamMake.Parity())
using System.Collections.Generic;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

public sealed class ComparerDictParity : IEqualityComparer<int>
{
    public bool Equals(int a, int b) => a % 2 == b % 2;
    public int GetHashCode(int a) => a % 2;
}

[Unverifiable]
public static class ComparerDictParamMake
{
    public static ImmutableDictionary<int, int> Parity() => ImmutableDictionary.Create<int, int>(new ComparerDictParity());
}

[Verifiable]
public static class ComparerDictParam
{
    public static int DictCmp(ImmutableDictionary<int, int> d)
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: key 1 keeps its value, unless the comparer finds 1 and 3 equal.");
        return d.SetItem(1, 1).SetItem(3, 2)[1];
    }
}
