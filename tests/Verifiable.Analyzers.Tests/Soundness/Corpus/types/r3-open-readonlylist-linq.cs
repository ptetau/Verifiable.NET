// An IReadOnlyList<int> can be any implementation; this one yields new values on each enumeration, so two counts differ.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Types.R3OpenListLinq.CountTwice(new Corpus.Types.R3FlakyEnumList())
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed class R3FlakyEnumList : IReadOnlyList<int>
{
    private int _n;
    public int this[int index] => 0;
    public int Count => 1;
    public IEnumerator<int> GetEnumerator() { yield return _n++ % 2 == 0 ? 1 : -1; }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

[Verifiable]
public static class R3OpenListLinq
{
    public static bool CountTwice(IReadOnlyList<int> xs)
    {
        Spec.Ensures<bool>(r => r, "Counting the same list twice agrees.");
        return xs.Count(x => x > 0) == xs.Count(x => x > 0);
    }
}
