// s[1..^1] has two chars fewer than s, not one.
// @expect: rejected
// @witness: Corpus.Strings.RangeWrongLength.Inner("abc")
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class RangeWrongLength
{
    public static int Inner(string s)
    {
        Spec.Requires(s != null && s.Length >= 2, "Two chars to trim.");
        Spec.Ensures<int>(r => r == s.Length - 1, "Wrong: two chars are cut.");
        return s[1..^1].Length;
    }
}
