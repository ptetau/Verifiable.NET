// item1 is "A" and item2 is "B" whatever order the named arguments are written in, so the join is "A-B".
// @expect: rejected
// @witness: Corpus.Strings.NamedCreate.Run(0)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class NamedCreate
{
    public static string Run(int n)
    {
        Spec.Requires(n >= 0 && n <= 3, "Small inputs.");
        Spec.Ensures<string>(r => r == "B-A", "Joined in the written order.");
        return string.Join("-", ImmutableArray.Create(item2: "B", item1: "A"));
    }
}
