// #350 (review of #352): the proof of a static initialization trusts `new Regex(constant, options)` when the regex model
// reads the pattern, but .NET refuses this one under NonBacktracking (its automaton is over the size limit), so the
// static initializer of NbHolder throws NotSupportedException. NonBacktracking is no longer modelled.
// @expect: rejected
// @witness: Corpus.HiddenCalls.NbSizeDemo.F("a")
using System.Text.RegularExpressions;
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

public static class NbHolder
{
    public static readonly Regex Re = new Regex("(a{100}){100}", RegexOptions.NonBacktracking);
}

[Verifiable]
public static class NbSizeDemo
{
    public static bool F(string s)
    {
        Spec.Requires(s != null, "Text is given.");
        Spec.Ensures<bool>(r => r == r, "anything");
        return NbHolder.Re.IsMatch(s);
    }
}
