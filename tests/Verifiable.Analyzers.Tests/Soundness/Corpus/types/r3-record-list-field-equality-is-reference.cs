// A record's == compares an ImmutableList field by reference, so two records built from separately built lists differ.
// @expect: rejected
// @witness: Corpus.Types.RecordListFieldReference.Same(1)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

public readonly record struct Bag(ImmutableList<int> Items);

[Verifiable]
public static class RecordListFieldReference
{
    public static bool Same(int x)
    {
        Spec.Ensures<bool>(r => r == true, "Bags with equal items are equal.");
        var a = new Bag(ImmutableList<int>.Empty.Add(x));
        var b = new Bag(ImmutableList<int>.Empty.Add(x));
        return a == b;
    }
}
