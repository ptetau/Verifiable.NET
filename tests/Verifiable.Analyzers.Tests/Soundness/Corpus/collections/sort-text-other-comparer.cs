// Only StringComparer.Ordinal is a comparer the model knows.
// @expect: rejected
// @witness: Corpus.Collections.SortTextOtherComparer.Run()
using System;
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SortTextOtherComparer
{
    public static ImmutableList<string> Run()
    {
        ImmutableList<string> codes = ["a", "B"];
        Spec.Ensures<ImmutableList<string>>(r => r[0] == "B", "By code unit.");
        return codes.OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToImmutableList();
    }
}
