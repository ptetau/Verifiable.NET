// `$"Item {item}"` calls item.ToString() too, here unverified code that throws. A [Verifiable] method must not call it
// unseen (VER006).
// @expect: rejected
// @witness: Corpus.Strings.R3InterpolationToString.Label(1)
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

public readonly record struct Item3i(int Id)
{
    public override string ToString() => Id > 0 ? throw new InvalidOperationException("No label.") : "none";
}

[Verifiable]
public static class R3InterpolationToString
{
    public static string Label(int id)
    {
        Spec.Requires(id >= 0, "An id.");
        return $"Item {new Item3i(id)}";
    }
}
