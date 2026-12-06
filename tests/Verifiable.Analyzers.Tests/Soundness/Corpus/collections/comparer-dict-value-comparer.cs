// #267: the key comparer is stated, the value comparer is not. SetItem keeps the old value when the value comparer finds it
// equal to the new one, so the new value need not be there.
// @expect: rejected
// @witness: Corpus.Collections.ComparerDictValue.Set(Corpus.Collections.ComparerDictValueMake.AllValuesEqual())
using System.Collections.Generic;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

public sealed class ComparerDictValueAllEqual : IEqualityComparer<int>
{
    public bool Equals(int a, int b) => true;
    public int GetHashCode(int a) => 0;
}

[Unverifiable]
public static class ComparerDictValueMake
{
    public static ImmutableDictionary<int, int> AllValuesEqual() =>
        ImmutableDictionary.Create<int, int>(EqualityComparer<int>.Default, new ComparerDictValueAllEqual()).Add(1, 5);
}

[Verifiable]
public static class ComparerDictValue
{
    public static int Set(ImmutableDictionary<int, int> d)
    {
        Spec.Requires(d.KeyComparer == EqualityComparer<int>.Default, "The default key comparer.");
        Spec.Ensures<int>(r => r == 3, "Wrong: an equal old value stays.");
        return d.SetItem(1, 3)[1];
    }
}
