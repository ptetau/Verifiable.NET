// `"Item " + item` calls item.ToString(), here unverified code that throws. A [Verifiable] method must not call it
// unseen (VER006). (Before #146 the implicit ToString call of a string concatenation was never checked.)
// @expect: rejected
// @witness: Corpus.Strings.R3ConcatToString.Label(1)
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

public readonly record struct Item3(int Id)
{
    public override string ToString() => Id > 0 ? throw new InvalidOperationException("No label.") : "none";
}

[Verifiable]
public static class R3ConcatToString
{
    public static string Label(int id)
    {
        Spec.Requires(id >= 0, "An id.");
        return "Item " + new Item3(id);
    }
}
