// A cast that tests the runtime type, passed straight to a collection builder or a LINQ operator, was stepped over by
// the shortcuts that read the sequence and never checked: an ImmutableArray<int> is no IEnumerable<long>, so each cast
// below throws InvalidCastException (second review of #247).
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Collections.RuntimeTypeCastInSequence.ToList(System.Collections.Immutable.ImmutableArray.Create(1, 2))
// @witness: Corpus.Collections.RuntimeTypeCastInSequence.CreateRange(System.Collections.Immutable.ImmutableArray.Create(1, 2))
// @witness: Corpus.Collections.RuntimeTypeCastInSequence.AddRange(System.Collections.Immutable.ImmutableList.Create(1), System.Collections.Immutable.ImmutableList.Create(2L))
// @witness: Corpus.Collections.RuntimeTypeCastInSequence.Union(System.Collections.Immutable.ImmutableHashSet<int>.Empty, System.Collections.Immutable.ImmutableHashSet.Create(2L))
// @witness: Corpus.Collections.RuntimeTypeCastInSequence.Where(System.Collections.Immutable.ImmutableArray.Create(1, 2))
// @witness: Corpus.Collections.RuntimeTypeCastInSequence.CountDirect(System.Collections.Immutable.ImmutableArray.Create(1, 2))
// @witness: Corpus.Collections.RuntimeTypeCastInSequence.ToArr(System.Collections.Immutable.ImmutableList.Create(1))
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class RuntimeTypeCastInSequence
{
    public static int ToList(ImmutableArray<int> arr)
    {
        Spec.Requires(!arr.IsDefault, "Not default.");
        Spec.Ensures<int>(r => r == arr.Length, "Wrong: the cast throws.");
        return ((IEnumerable<long>)(object)arr).ToImmutableList().Count;
    }

    public static int CreateRange(ImmutableArray<int> arr)
    {
        Spec.Requires(!arr.IsDefault, "Not default.");
        Spec.Ensures<int>(r => r == arr.Length, "Wrong: the cast throws.");
        return ImmutableArray.CreateRange((IEnumerable<long>)(object)arr).Length;
    }

    public static int AddRange(ImmutableList<int> a, ImmutableList<long> b)
    {
        Spec.Requires(a is not null && b is not null, "Not null.");
        Spec.Ensures<int>(r => r == a.Count + b.Count, "Wrong: the cast throws.");
        return a.AddRange((IEnumerable<int>)(object)b).Count;
    }

    public static int Union(ImmutableHashSet<int> a, ImmutableHashSet<long> b)
    {
        Spec.Requires(a is not null && b is not null && a.Count == 0, "Not null, a empty.");
        Spec.Ensures<int>(r => r == b.Count, "Wrong: the cast throws.");
        return a.Union((IEnumerable<int>)(object)b).Count;
    }

    public static int Where(ImmutableArray<int> arr)
    {
        Spec.Requires(!arr.IsDefault, "Not default.");
        Spec.Ensures<int>(r => r == arr.Length, "Wrong: the cast throws.");
        return ((IEnumerable<long>)(object)arr).Where(x => true).Count();
    }

    public static int CountDirect(ImmutableArray<int> arr)
    {
        Spec.Requires(!arr.IsDefault, "Not default.");
        Spec.Ensures<int>(r => r == arr.Length, "Wrong: the cast throws.");
        return ((IEnumerable<long>)(object)arr).Count();
    }

    public static int ToArr(ImmutableList<int> l)
    {
        Spec.Requires(l is not null, "Not null.");
        Spec.Ensures<int>(r => r == l.Count, "Wrong: the cast throws.");
        return ((IEnumerable<long>)(object)l).ToImmutableArray().Length;
    }
}
