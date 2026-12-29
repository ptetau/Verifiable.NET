// Text sorts by the language of the machine unless the sort says StringComparer.Ordinal: "a" goes before "B" in most.
// @expect: rejected
// @witness: Corpus.Collections.SortTextByLanguage.Run()
using System;
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SortTextByLanguage
{
    public static ImmutableList<string> Run()
    {
        ImmutableList<string> codes = ["a", "B"];
        Spec.Ensures<ImmutableList<string>>(r => r[0] == "B", "By code unit.");
        return codes.OrderBy(c => c).ToImmutableList();
    }
}
