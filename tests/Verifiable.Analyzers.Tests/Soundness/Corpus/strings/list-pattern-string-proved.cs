// List patterns on a string read its chars and its Substring; a null string matches none of them.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class ListPatternString
{
    public static bool Ends(string s)
    {
        Spec.Ensures<bool>(r => r == (s != null && s.Length >= 2 && s[0] == 'a' && s[s.Length - 1] == 'z'), "From a to z.");
        return s is ['a', .., 'z'];
    }

    public static string Middle(string s)
    {
        Spec.Requires(s != null && s.Length >= 2, "Two chars at least.");
        Spec.Ensures<string>(r => r == s.Substring(1, s.Length - 2), "All but the ends.");
        return s is [_, .. var m, _] ? m : "";
    }

    public static int Kind(string? s)
    {
        Spec.Ensures<int>(r => r == (s == null ? 2 : s.Length == 0 ? 0 : 1), "Null, empty or not.");
        return s switch { [] => 0, [_, ..] => 1, null => 2 };
    }
}
