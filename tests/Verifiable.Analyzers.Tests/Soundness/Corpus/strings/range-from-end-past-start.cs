// s[^k..] with k longer than the string starts before it, which throws.
// @expect: rejected
// @witness: Corpus.Strings.RangeFromEndPastStart.Suffix("ab", 3)
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class RangeFromEndPastStart
{
    public static string Suffix(string s, int k)
    {
        Spec.Requires(s != null && k >= 0 && k <= 10, "A distance from the end.");
        Spec.Ensures<string>(r => r.Length == k, "The last k chars.");
        return s[^k..];
    }
}
