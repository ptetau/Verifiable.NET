// An IImmutableList<int> can be any implementation, not only ImmutableList<int>; this one returns a new value on every read.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Types.R3OpenImmList.Twice(new Corpus.Types.R3FlakyImmList())
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed class R3FlakyImmList : IImmutableList<int>
{
    private int _n;
    public int this[int index] => _n++;
    public int Count => 1;
    public IEnumerator<int> GetEnumerator() { yield return _n++; }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    public IImmutableList<int> Add(int value) => throw new NotSupportedException();
    public IImmutableList<int> AddRange(IEnumerable<int> items) => throw new NotSupportedException();
    public IImmutableList<int> Clear() => throw new NotSupportedException();
    public int IndexOf(int item, int index, int count, IEqualityComparer<int>? equalityComparer) => throw new NotSupportedException();
    public IImmutableList<int> Insert(int index, int element) => throw new NotSupportedException();
    public IImmutableList<int> InsertRange(int index, IEnumerable<int> items) => throw new NotSupportedException();
    public int LastIndexOf(int item, int index, int count, IEqualityComparer<int>? equalityComparer) => throw new NotSupportedException();
    public IImmutableList<int> Remove(int value, IEqualityComparer<int>? equalityComparer) => throw new NotSupportedException();
    public IImmutableList<int> RemoveAll(Predicate<int> match) => throw new NotSupportedException();
    public IImmutableList<int> RemoveAt(int index) => throw new NotSupportedException();
    public IImmutableList<int> RemoveRange(IEnumerable<int> items, IEqualityComparer<int>? equalityComparer) => throw new NotSupportedException();
    public IImmutableList<int> RemoveRange(int index, int count) => throw new NotSupportedException();
    public IImmutableList<int> Replace(int oldValue, int newValue, IEqualityComparer<int>? equalityComparer) => throw new NotSupportedException();
    public IImmutableList<int> SetItem(int index, int value) => throw new NotSupportedException();
}

[Verifiable]
public static class R3OpenImmList
{
    public static int Twice(IImmutableList<int> xs)
    {
        Spec.Requires(xs.Count > 0 && xs.Count < 100, "Not empty.");
        Spec.Ensures<int>(r => r == 0, "The same element read twice.");
        return xs[0] - xs[0];
    }
}
