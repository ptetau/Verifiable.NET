// [A-[A]] is "A minus A" (an empty class) in .NET, then a literal ']' is NOT left over: the class swallows both brackets, so "A]" does not match.
// @expect: rejected
// @witness: Corpus.Strings.SubtractAfterChar.Matches("A]")
using System.Text.RegularExpressions;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class SubtractAfterChar
{
    public static bool Matches(string s)
    {
        Spec.Requires(s == "A]", "Exactly the text A].");
        Spec.Ensures<bool>(r => r == true, "Wrongly reads the pattern as the range A-[ followed by a literal ].");
        return Regex.IsMatch(s, "^[A-[A]]\\z");
    }
}
