// #267: a set held in a record that came in may use any comparer, as a parameter may.
// @expect: rejected
// @witness: Corpus.Collections.ComparerRecordField.Has(Corpus.Collections.ComparerRecordFieldMake.Parity())
using System.Collections.Generic;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

public sealed class ComparerRecordParity : IEqualityComparer<int>
{
    public bool Equals(int a, int b) => a % 2 == b % 2;
    public int GetHashCode(int a) => a % 2;
}

[Verifiable]
public sealed record ComparerBox(ImmutableHashSet<int> Items, int Tag);

[Unverifiable]
public static class ComparerRecordFieldMake
{
    public static ComparerBox Parity() => new ComparerBox(ImmutableHashSet.Create<int>(new ComparerRecordParity()), 0);
}

[Verifiable]
public static class ComparerRecordField
{
    public static bool Has(ComparerBox b)
    {
        Spec.Requires(b is not null, "A box.");
        Spec.Requires(!b.Items.Contains(3), "3 is not there.");
        Spec.Ensures<bool>(r => !r, "Wrong: under a parity comparer 1 and 3 are one member.");
        var c = b with { Tag = 1 };
        return c.Items.Add(1).Contains(3);
    }
}
