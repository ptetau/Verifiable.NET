// Right: named arguments bind by name, so ImmutableArray.Create(item2: "B", item1: "A") is ["A", "B"].
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class NamedCreateProved
{
    public static string Run(int n)
    {
        Spec.Requires(n >= 0 && n <= 3, "Small inputs.");
        Spec.Ensures<string>(r => r == "A-B", "Joined in parameter order.");
        return string.Join("-", ImmutableArray.Create(item2: "B", item1: "A"));
    }
}
