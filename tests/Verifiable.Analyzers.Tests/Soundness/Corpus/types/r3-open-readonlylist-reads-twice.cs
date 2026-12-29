// An IReadOnlyList<int> can be any implementation; this one returns a new value on every read, so xs[0] - xs[0] is not 0.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Types.R3OpenList.Twice(new Corpus.Types.R3FlakyList())
using System.Collections;
using System.Collections.Generic;
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed class R3FlakyList : IReadOnlyList<int>
{
    private int _n;
    public int this[int index] => _n++;
    public int Count => 1;
    public IEnumerator<int> GetEnumerator() { yield return _n++; }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

[Verifiable]
public static class R3OpenList
{
    public static int Twice(IReadOnlyList<int> xs)
    {
        Spec.Requires(xs.Count > 0 && xs.Count < 100, "Not empty.");
        Spec.Ensures<int>(r => r == 0, "The same element read twice.");
        return xs[0] - xs[0];
    }
}
