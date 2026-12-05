// s[^0] is s[s.Length], one past the last char, so it throws IndexOutOfRangeException.
// @expect: rejected
// @witness: Corpus.Strings.IndexFromEndZero.Last("abc", 0)
// @witness: Corpus.Strings.IndexFromEndZero.Last("abc", 4)
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class IndexFromEndZero
{
    public static char Last(string s, int k)
    {
        Spec.Requires(s != null && k >= 0, "A distance from the end.");
        Spec.Ensures<char>(r => r >= 'a', "Any char counts.");
        return s[^k];
    }
}
