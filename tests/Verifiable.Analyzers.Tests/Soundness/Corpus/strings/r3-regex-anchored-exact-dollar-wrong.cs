// Wrong: ^a\.b$ matches "a.b\n" too, so a match does not mean the length is 3.
// @expect: rejected
// @witness: Corpus.Strings.AnchoredExactDollar.Is("a.b\n")
using System.Text.RegularExpressions;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class AnchoredExactDollar
{
    public static bool Is(string s)
    {
        Spec.Requires(s != null, "Text is given.");
        Spec.Ensures<bool>(r => !r || s.Length == 3, "A match has length 3.");
        return Regex.IsMatch(s, @"^a\.b$");
    }
}
