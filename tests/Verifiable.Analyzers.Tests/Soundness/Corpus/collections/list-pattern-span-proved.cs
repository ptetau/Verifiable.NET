// List patterns on a span read its length, its items and its Slice, as the span members do.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class ListPatternSpan
{
    public static int Ends(ReadOnlySpan<int> xs)
    {
        Spec.Ensures(Spec.Result<int>() == (xs.Length == 0 ? 0 : xs.Length == 1 ? xs[0] : xs[xs.Length - 1]), "The last item, or 0.");
        return xs switch { [] => 0, [var a] => a, [_, .., var z] => z };
    }

    public static int Second(ReadOnlySpan<int> xs)
    {
        Spec.Requires(xs.Length >= 3, "At least three items.");
        Spec.Ensures(Spec.Result<int>() == xs[1], "The middle starts at the second item.");
        return xs is [_, .. var mid, _] ? mid[0] : -1;
    }
}
