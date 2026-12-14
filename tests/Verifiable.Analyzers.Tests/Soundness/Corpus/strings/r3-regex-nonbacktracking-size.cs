// The static Regex.IsMatch was proved for any pattern the regex model reads, but .NET refuses this one under
// NonBacktracking (its automaton is over the size limit) with NotSupportedException. NonBacktracking is no longer
// modelled (review of #352; also on main).
// @expect: rejected
// @witness: Corpus.Strings.NbSize.F("a")
using System.Text.RegularExpressions;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class NbSize
{
    public static bool F(string s)
    {
        Spec.Requires(s != null, "Text is given.");
        Spec.Ensures<bool>(r => r == r, "anything");
        return Regex.IsMatch(s, "(a{100}){100}", RegexOptions.NonBacktracking);
    }
}
