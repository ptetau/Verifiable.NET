// #267: a set that came in may use any comparer. Under one that compares by parity, 3 is found after adding 1, although it was
// not there before.
// @expect: rejected
// @witness: Corpus.Collections.ComparerSetParam.SetCmp(Corpus.Collections.ComparerSetParamMake.Parity())
using System.Collections.Generic;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

public sealed class ComparerSetParity : IEqualityComparer<int>
{
    public bool Equals(int a, int b) => a % 2 == b % 2;
    public int GetHashCode(int a) => a % 2;
}

[Unverifiable]
public static class ComparerSetParamMake
{
    public static ImmutableHashSet<int> Parity() => ImmutableHashSet.Create<int>(new ComparerSetParity());
}

[Verifiable]
public static class ComparerSetParam
{
    public static bool SetCmp(ImmutableHashSet<int> s)
    {
        Spec.Requires(!s.Contains(3), "3 is not there.");
        Spec.Ensures<bool>(r => !r, "Wrong: adding 1 does not add 3, unless the comparer finds 1 and 3 equal.");
        return s.Add(1).Contains(3);
    }
}
