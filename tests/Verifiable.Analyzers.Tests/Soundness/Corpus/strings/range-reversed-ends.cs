// A range whose start is after its end throws ArgumentOutOfRangeException, as does one that ends past the string.
// @expect: rejected
// @witness: Corpus.Strings.RangeReversedEnds.Part("abcd", 3, 1)
// @witness: Corpus.Strings.RangeReversedEnds.Part("abcd", 1, 5)
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class RangeReversedEnds
{
    public static int Part(string s, int a, int b)
    {
        Spec.Requires(s != null && a >= 0 && b >= 0, "Two positions.");
        Spec.Ensures<int>(r => r >= 0, "A length is never negative.");
        return s[a..b].Length;
    }
}
